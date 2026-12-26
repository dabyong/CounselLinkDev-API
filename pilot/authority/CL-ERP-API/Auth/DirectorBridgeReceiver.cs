using System.Security.Claims;
using System.Security.Cryptography;
using System.Collections.Concurrent;
using CounselLink.DirectorIntegration;
using CounselLink.Erp.Hosting;
using CounselLink.Erp.Portal;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;

namespace CounselLink.Erp.Auth;

internal sealed class DirectorBridgeReceiver
{
    internal const string WorkloadHeader = "X-CL-Director-Workload";
    internal const string Prefix = "/internal/erp/director-integration";
    private readonly byte[] workloadHash;
    private readonly string verificationPem;
    private readonly DirectorBridgeExchange exchange = new(TimeProvider.System, new());
    private readonly ConcurrentDictionary<Guid, DirectorBridgeIdentity> linked = new();
    private readonly DirectorConfirmationRelay relay = new();

    internal DirectorBridgeReceiver(IConfiguration configuration)
    {
        var workload = configuration["DirectorIntegration:WorkloadSecret"];
        if (!RestrictedRuntime.Enabled(configuration) ||
            configuration["Authority:Issuer"] != PrivilegedPasskeys.Origin + "/" ||
            workload is not { Length: 64 } || !workload.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("Director integration requires the restricted loopback authority.");
        workloadHash = SHA256.HashData(Convert.FromHexString(workload));
        verificationPem = File.ReadAllText(configuration["DirectorIntegration:VerificationKeyFile"] ??
            throw new InvalidOperationException("Director integration verification key is required."));
        using var verifier = NewVerifier();
    }

    internal void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Prefix).WithMetadata(new PortalRoute()).RequireRateLimiting("credentials");
        group.MapPost("/challenge", Challenge);
        group.MapPost("/exchange", Exchange);
        group.MapPost("/revoke", Revoke);
        group.MapPost("/confirmation", Confirm);
        group.MapPost("/confirmation/receipt", Receipt);
        relay.Map(app);
    }

    private IResult Challenge(HttpContext http)
    {
        if (!Workload(http) || http.Request.QueryString.HasValue) return Results.StatusCode(403);
        return exchange.Begin() is { } challenge ? Results.Ok(new { challenge }) : Results.StatusCode(429);
    }

    private async Task<IResult> Exchange(HttpContext http, ExchangeRequest input, AuthorityData data)
    {
        if (!Workload(http) || http.Request.QueryString.HasValue) return Results.StatusCode(403);
        using var verifier = NewVerifier();
        var established = await exchange.Redeem(input.Assertion, verifier,
            async (identity, _) => await ProtectedDirectorBridgeIdentity.Resolve(identity, data) == identity.Account,
            http.RequestAborted);
        if (established is null) return Results.StatusCode(403);

        var sessionId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var deadline = established.SessionExpires.UtcDateTime;
        if (deadline <= now) return Results.Unauthorized();

        await using (var tx = await data.Begin())
        {
            var source = await data.One<SessionSource>("""
                SELECT a.Generation FROM auth.Account a JOIN [identity].UserAccount u ON u.AccountID=a.AccountId
                WHERE a.AccountId=@Account AND a.EmployeeId=@Employee AND a.StudentId IS NULL
                  AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED';
                """, new { established.Account, established.Employee });
            if (source is null) return Results.StatusCode(403);
            await data.Execute("""
                EXEC auth.CreateAuthoritySession @sid=@sid,@AccountId=@AccountId,@Generation=@Generation,@now=@now,@deadline=@deadline;
                """, new { sid = sessionId, AccountId = established.Account, source.Generation, now, deadline });
            await data.Audit("login_succeeded", Guid.NewGuid(), established.Account, sessionId);
            await tx.CommitAsync();
        }

        var identity = new ClaimsIdentity([new Claim(AuthorityHost.SessionClaim, sessionId.ToString("D"))], AuthorityHost.Cookie);
        await http.SignInAsync(AuthorityHost.Cookie, new ClaimsPrincipal(identity),
            new AuthenticationProperties { ExpiresUtc = deadline, IsPersistent = false });
        foreach (var item in linked)
            if (item.Value.SessionExpires <= DateTimeOffset.UtcNow) linked.TryRemove(item);
        linked.TryAdd(sessionId, established);
        return Results.NoContent();
    }

    private bool Workload(HttpContext http)
    {
        var headers = http.Request.Headers;
        if (!http.Request.IsHttps || headers.ContainsKey("Authorization") || headers.ContainsKey("Origin") ||
            headers.ContainsKey("Sec-Fetch-Site") || headers[WorkloadHeader].Count != 1 ||
            headers[WorkloadHeader][0] is not { Length: 64 } supplied || !supplied.All(char.IsAsciiHexDigit))
            return false;
        return CryptographicOperations.FixedTimeEquals(workloadHash, SHA256.HashData(Convert.FromHexString(supplied)));
    }

    private async Task<IResult> Revoke(HttpContext http, AuthorityData data)
    {
        if (!Workload(http) || http.Request.QueryString.HasValue) return Results.StatusCode(403);
        var cookie = await http.AuthenticateAsync(AuthorityHost.Cookie);
        if (!Guid.TryParseExact(cookie.Principal?.FindFirstValue(AuthorityHost.SessionClaim), "D", out var id) ||
            !linked.TryRemove(id, out _))
            return Results.NoContent();
        await using var tx = await data.Begin();
        var session = await data.GetSession(id);
        if (session is not null)
        {
            await data.Revoke(id);
            await data.Audit("portal_session_closed", Guid.NewGuid(), session.AccountId, id);
        }
        await tx.CommitAsync();
        await http.SignOutAsync(AuthorityHost.Cookie);
        return Results.NoContent();
    }

    private async Task<IResult> Confirm(HttpContext http, ConfirmationInput input, PortalStore store, AuthorityData data,
        PortalUpstreams upstream, IAntiforgery csrf)
    {
        if (!Workload(http) || http.Request.QueryString.HasValue) return Results.StatusCode(403);
        var authenticated = await LinkedSession(http);
        if (authenticated is not { } session) return Results.Unauthorized();
        return await PortalEndpoints.BridgePreview(http, store, data, upstream, csrf, relay, session.Source,
            session.Id, input.PreviewId);
    }

    private async Task<IResult> Receipt(HttpContext http, ReceiptInput input, PortalUpstreams upstream)
    {
        if (!Workload(http) || http.Request.QueryString.HasValue || !input.PasswordVerified ||
            input.Challenge is not { Length:43 }) return Results.StatusCode(403);
        var linkedSession=await LinkedSession(http);
        if (linkedSession is not { } session || session.Source.LegacySession!=input.LegacySession)
            return Results.Unauthorized();
        return await relay.Commit(http,input.Challenge,session.Source,session.Id,upstream);
    }

    private async Task<(Guid Id, DirectorBridgeIdentity Source)?> LinkedSession(HttpContext http)
    {
        var cookie = await http.AuthenticateAsync(AuthorityHost.Cookie);
        return Guid.TryParseExact(cookie.Principal?.FindFirstValue(AuthorityHost.SessionClaim), "D", out var id) &&
            linked.TryGetValue(id, out var source) && source.SessionExpires > DateTimeOffset.UtcNow ? (id, source) : null;
    }

    private ECDsa NewVerifier()
    {
        var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(verificationPem
            .Replace("-----BEGIN PUBLIC KEY-----", "", StringComparison.Ordinal)
            .Replace("-----END PUBLIC KEY-----", "", StringComparison.Ordinal)), out _);
        if (key.KeySize == 256) return key;
        key.Dispose();
        throw new InvalidOperationException("Director integration requires a P-256 verification key.");
    }

    private sealed record ExchangeRequest(string? Assertion);
    private sealed record ConfirmationInput(Guid PreviewId);
    private sealed record ReceiptInput(string? Challenge,bool PasswordVerified,Guid LegacySession);
    private sealed record SessionSource(int Generation);
}
