using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using CounselLink.Erp.Auth;
using CounselLink.Erp.DTOs;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;

namespace CounselLink.Erp.Resource;

public enum Policy
{
    Public, Reference, Employee, EmployeeSelf, StudentSelf, StudentOrScope, CounselorScope, Parent
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class ErpPolicyAttribute(Policy policy, bool confidential = false) : Attribute
{
    public Policy Policy { get; } = policy;
    public bool Confidential { get; } = confidential;
}

internal sealed record ErpActor(Guid Subject, Guid SessionId, string TokenId, string Audience,
    DateTime ExpiresUtc, string Id, bool Student, string AccessToken);

internal sealed class AccessSignature(AuthoritySettings settings, X509Certificate2 signing)
{
    private static readonly JsonWebTokenHandler Jwt = new() { MapInboundClaims = false };

    internal async Task<(ClaimsIdentity Identity, DateTime Expiry)?> Validate(string raw, string audience)
    {
        if (raw.Length > 8192 || raw.Count(c => c == '.') != 2 || !Jwt.CanReadToken(raw))
            return null;
        var valid = await Jwt.ValidateTokenAsync(raw, new TokenValidationParameters
        {
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateIssuer = true,
            ValidIssuer = settings.Issuer.AbsoluteUri,
            ValidateAudience = true,
            ValidAudience = audience,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new X509SecurityKey(signing),
            TryAllIssuerSigningKeys = false,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidTypes = ["at+jwt"]
        });
        if (!valid.IsValid || valid.SecurityToken is not JsonWebToken jwt ||
            !jwt.Audiences.SequenceEqual([audience], StringComparer.Ordinal) || string.IsNullOrEmpty(jwt.Kid) ||
            string.IsNullOrEmpty(jwt.Id) || jwt.IssuedAt == DateTime.MinValue ||
            jwt.IssuedAt > DateTime.UtcNow || jwt.ValidTo <= jwt.IssuedAt ||
            jwt.ValidTo - jwt.IssuedAt > TimeSpan.FromMinutes(15))
            return null;
        return (valid.ClaimsIdentity, jwt.ValidTo);
    }
}

internal sealed class ResourceIdentity(AuthorityData data, AccessSignature? signatures = null, SimpleSessions? simple = null)
{
    internal static string? Bearer(HttpRequest request)
    {
        if (request.Headers.Authorization.Count != 1 ||
            !AuthenticationHeaderValue.TryParse(request.Headers.Authorization[0], out var header) ||
            !string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            return null;
        return header.Parameter;
    }

    internal async Task<ErpActor?> Authenticate(string? raw, string audience)
    {
        if (simple is not null) return await simple.Authenticate(raw, audience, data);
        if (raw is null || signatures is null || await signatures.Validate(raw, audience) is not { } signed)
            return null;
        var principal = new ClaimsPrincipal(signed.Identity);
        if (!Guid.TryParseExact(principal.FindFirstValue("sub"), "D", out var subject) ||
            !Guid.TryParseExact(principal.FindFirstValue("sid"), "D", out var session) ||
            principal.GetTokenId() is not { Length: > 0 and <= 450 } tokenId)
            return null;
        await using var tx = await data.Begin();
        var live = await data.GetLiveAccess(tokenId, audience);
        await tx.CommitAsync();
        return live is not null && live.AccountId == subject && live.SessionId == session
            ? new ErpActor(subject, session, tokenId, audience, signed.Expiry, live.Alias, live.StudentId is not null, raw)
            : null;
    }

    internal async Task<bool> RecordLive(ErpActor actor, string code)
    {
        await using var tx = await data.Begin();
        var live = simple is null
            ? await data.GetLiveAccess(actor.TokenId, actor.Audience)
            : await data.GetSession(actor.SessionId);
        var active = actor.ExpiresUtc > DateTime.UtcNow && live is not null && live.SessionId == actor.SessionId &&
            live.AccountId == actor.Subject && string.Equals(live.Alias, actor.Id, StringComparison.Ordinal);
        if (active)
            await data.Audit(code, Guid.NewGuid(), actor.Subject, actor.SessionId);
        await tx.CommitAsync();
        return active;
    }
}

internal sealed class ErpFactsPolicy;

internal static class ResourceGate
{
    internal static readonly object ActorKey = new();

    internal static async Task Apply(HttpContext http, RequestDelegate next)
    {
        var endpoint = http.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<ErpFactsPolicy>() is not null)
        {
            if (!await AuthorizationFacts.AuthenticateWorkload(http,
                http.RequestServices.GetRequiredService<AuthorityData>(),
                http.RequestServices.GetRequiredService<IOpenIddictApplicationManager>()))
            {
                http.Response.StatusCode = 401;
                http.Response.Headers.WWWAuthenticate = "Basic";
                await http.Response.WriteAsJsonAsync(new ResponseResult<object>("workload_required", null), http.RequestAborted);
                return;
            }
            await next(http);
            return;
        }

        if (endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>() is null)
        {
            await next(http);
            return;
        }

        var rule = endpoint.Metadata.GetMetadata<ErpPolicyAttribute>();
        if (rule is null)
        {
            await Error(http, 503, "authorization_unavailable");
            return;
        }
        if (rule.Policy == Policy.Public)
        {
            await next(http);
            return;
        }

        var identity = http.RequestServices.GetRequiredService<ResourceIdentity>();
        var actor = await identity.Authenticate(ResourceIdentity.Bearer(http.Request), AuthorityHost.ErpAudience);
        if (actor is null)
        {
            await Error(http, 401, "invalid_token");
            return;
        }

        var policy = rule.Policy;
        if ((policy is Policy.Employee or Policy.EmployeeSelf or Policy.CounselorScope) && actor.Student ||
            policy == Policy.StudentSelf && !actor.Student)
        {
            await Deny(403, "operation_forbidden");
            return;
        }
        var scoped = !actor.Student && (policy is Policy.StudentOrScope or Policy.Parent or Policy.CounselorScope);
        if (!scoped && (policy is Policy.StudentSelf or Policy.EmployeeSelf or Policy.StudentOrScope))
        {
            if (http.Request.RouteValues["idNumber"] is not string id || !ValidId(id))
            {
                await Deny(400, "invalid_input");
                return;
            }
            if (!string.Equals(id, actor.Id, StringComparison.Ordinal))
            {
                await Deny(404, "resource_not_found");
                return;
            }
            http.Request.RouteValues["idNumber"] = actor.Id;
        }

        http.Items[ActorKey] = actor;
        if (scoped)
        {
            if (!http.RequestServices.GetRequiredService<CounselorScope>().Configured)
            {
                await Deny(503, "scope_unavailable");
                return;
            }
        }
        else if (!await identity.RecordLive(actor, rule.Confidential ? "erp_confidential_read" : "erp_read"))
        {
            await Error(http, 401, "invalid_token");
            return;
        }

        await next(http);

        async Task Deny(int status, string reason)
        {
            var stillActive = await identity.RecordLive(actor, status == 503 ? "erp_scope_unavailable" : "erp_denied");
            await Error(http, stillActive ? status : 401, stillActive ? reason : "invalid_token");
        }
    }

    internal static ErpActor Actor(HttpContext context) => (ErpActor)context.Items[ActorKey]!;

    internal static bool ValidId(string id) => id.Length is > 0 and <= 7 &&
        id.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c));

    internal static Task Error(HttpContext http, int status, string message)
    {
        http.Response.StatusCode = status;
        if (status == 401)
            http.Response.Headers.WWWAuthenticate = "Bearer";
        return http.Response.WriteAsJsonAsync(new ResponseResult<object>(message, null), http.RequestAborted);
    }
}

