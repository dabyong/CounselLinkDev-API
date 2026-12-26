using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using CounselLink.Erp.Portal;
using Microsoft.AspNetCore.WebUtilities;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static CounselLink.Erp.Auth.AuthorityHost;

namespace CounselLink.Erp.Auth;

internal static class AuthorityEndpoints
{
    private const string Server = OpenIddictServerAspNetCoreDefaults.AuthenticationScheme;

    internal static async Task<IResult> Authorize(HttpContext http, AuthorityData data,
        IOpenIddictApplicationManager applications, IOpenIddictAuthorizationManager authorizations,
        IAntiforgery csrf, IDataProtectionProvider protector)
    {
        var request = http.GetOpenIddictServerRequest()!;
        var audience = Audience(request.ClientId);
        if (audience is null || request.CodeChallengeMethod != CodeChallengeMethods.Sha256 ||
            request.ResponseMode != ResponseModes.FormPost || string.IsNullOrEmpty(request.Nonce) ||
            string.IsNullOrEmpty(request.State) || !request.GetScopes().Contains(audience) ||
            request.GetScopes().Any(scope => scope != audience && scope != Scopes.OpenId && scope != Scopes.OfflineAccess) ||
            !request.GetScopes().Contains(Scopes.OpenId) || !request.GetScopes().Contains(Scopes.OfflineAccess))
            return Reject(Errors.InvalidRequest);

        var session = await CookieSession(http, data);
        if (session is null)
        {
            var state = protector.CreateProtector("Phase5B.Authorize").ToTimeLimitedDataProtector()
                .Protect(http.Request.QueryString.Value!, TimeSpan.FromMinutes(5));
            var form = Fields(csrf, http) + Hidden("pending", state) +
                "<label>Student or employee ID <input name=\"alias\" required></label>" +
                "<label>Password <input name=\"password\" type=\"password\" required></label>" +
                "<label><input name=\"remember\" type=\"checkbox\" value=\"1\">Stay signed in</label>";
            return Html("/guidance/sign-in", form, "Sign in");
        }

        var grant = await data.GetGrant(session.SessionId, audience);
        if (grant is { Issued: true }) return Reject(Errors.InvalidRequest);

        var identity = new ClaimsIdentity(Server, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, session.AccountId.ToString("D"));
        identity.SetClaim(SessionClaim, session.SessionId.ToString("D")).SetDestinations(claim =>
            claim.Type == SessionClaim ? [Destinations.AccessToken] : []);
        var principal = new ClaimsPrincipal(identity);
        principal.SetScopes(request.GetScopes());
        principal.SetResources(audience);
        if (grant is null)
        {
            var app = await applications.FindByClientIdAsync(request.ClientId!);
            var descriptor = new OpenIddictAuthorizationDescriptor
            {
                ApplicationId = await applications.GetIdAsync(app!),
                Status = Statuses.Valid,
                Subject = session.AccountId.ToString("D"),
                Type = AuthorizationTypes.Permanent
            };
            descriptor.Scopes.UnionWith(principal.GetScopes());
            var authorization = await authorizations.CreateAsync(descriptor);
            var authorizationId = await authorizations.GetIdAsync(authorization);
            grant = new Grant(session.SessionId, audience, request.ClientId!, authorizationId!, false);
            await data.Execute("EXEC auth.CreateSessionGrant @SessionId=@SessionId,@Audience=@Audience,@ClientId=@ClientId,@AuthorizationId=@AuthorizationId;", grant);
        }
        principal.SetAuthorizationId(grant.AuthorizationId);
        await data.Execute("EXEC auth.TouchAuthoritySession @SessionId=@SessionId;",
            new { session.SessionId });
        // The only script on this response is OpenIddict's encoded form-post callback submission.
        http.Response.Headers.ContentSecurityPolicy =
            "default-src 'none'; script-src 'unsafe-inline'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";
        return Results.SignIn(principal, authenticationScheme: Server);
    }

    internal static async Task<IResult> Token(HttpContext http, AuthorityData data)
    {
        var request = http.GetOpenIddictServerRequest()!;
        var authenticated = await http.AuthenticateAsync(Server);
        var principal = authenticated.Principal;
        if (principal is null || Audience(request.ClientId) is not { } audience ||
            !Guid.TryParse(principal.GetClaim(SessionClaim), out var sid) ||
            await data.GetSession(sid) is not { } session ||
            principal.GetClaim(Claims.Subject) != session.AccountId.ToString("D") ||
            await data.GetGrant(sid, audience) is not { } grant ||
            grant.AuthorizationId != principal.GetAuthorizationId() || grant.ClientId != request.ClientId ||
            principal.GetResources().Length != 1 || !principal.GetResources().Contains(audience) ||
            (request.IsRefreshTokenGrantType() && !grant.Issued) ||
            (request.IsAuthorizationCodeGrantType() && grant.Issued))
            return Reject(Errors.InvalidGrant);

        var remaining = session.DeadlineUtc - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero) return Reject(Errors.InvalidGrant);
        principal.SetAccessTokenLifetime(Min(remaining, TimeSpan.FromMinutes(15)));
        principal.SetRefreshTokenLifetime(remaining);
        if (request.IsAuthorizationCodeGrantType())
            await data.Execute("EXEC auth.MarkAuthorityGrantIssued @AuthorizationId=@AuthorizationId;", grant);
        await data.Audit(request.IsRefreshTokenGrantType() ? "refresh_rotated" : "grant_issued",
            Guid.NewGuid(), session.AccountId, sid);
        return Results.SignIn(principal, authenticationScheme: Server);
    }

    internal static async Task<IResult> SignIn(HttpContext http, AuthorityData data, Passwords passwords,
        IAntiforgery csrf, IDataProtectionProvider protector, AuthoritySettings settings)
    {
        if (!await IsForm(http, csrf, settings)) return Results.StatusCode(403);
        var form = await http.Request.ReadFormAsync();
        var alias = Alias(form["alias"].ToString());
        var password = form["password"].ToString();
        var account = alias is null ? null : await data.GetAccount(alias);
        var result = passwords.Verify(account?.PasswordHash, password.Length <= 256 ? password : "");
        if (account is not { State: "ACTIVE" } || result == PasswordVerificationResult.Failed ||
            password.Length is 0 or > 256)
        {
            await data.Audit("login_failed", Guid.NewGuid());
            return Results.Json(new { code = "invalid_credentials" }, statusCode: 401);
        }

        string pending;
        try
        {
            pending = protector.CreateProtector("Phase5B.Authorize").ToTimeLimitedDataProtector()
                .Unprotect(form["pending"].ToString());
        }
        catch (CryptographicException) { return Results.BadRequest(); }
        if (!pending.StartsWith('?')) return Results.BadRequest();
        var sid = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var persistent = form["remember"] == "1";
        var parameters=QueryHelpers.ParseQuery(pending);
        if (parameters["redirect_uri"].ToString()==new Uri(settings.Issuer,PortalUpstreams.CallbackPath).AbsoluteUri)
        {
            if (http.RequestServices.GetService<PortalStore>() is null ||
                await PortalEndpoints.Remember(http,parameters["state"].ToString()) is not { } remember)
                return Results.StatusCode(403);
            persistent=remember;
        }
        var deadline = now.Add(persistent ? TimeSpan.FromDays(7) : TimeSpan.FromHours(8));

        if (await CookieSession(http, data) is { } previous) await data.Revoke(previous.SessionId);
        await data.Execute("EXEC auth.CreateAuthoritySession @sid=@sid,@AccountId=@AccountId,@Generation=@Generation,@now=@now,@deadline=@deadline;", new { sid, account.AccountId, account.Generation, now, deadline });
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            await data.Execute("EXEC auth.RehashCredential @hash=@hash,@AccountId=@AccountId;",
                new { hash = passwords.Hash(password), account.AccountId });
        await data.Audit("login_succeeded", Guid.NewGuid(), account.AccountId, sid);
        var identity = new ClaimsIdentity([new Claim(SessionClaim, sid.ToString("D"))], AuthorityHost.Cookie);
        await http.SignInAsync(AuthorityHost.Cookie, new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = persistent, ExpiresUtc = deadline });
        return Results.LocalRedirect("/connect/authorize" + pending);
    }

    internal static IResult CredentialForm(HttpContext http, IAntiforgery csrf) =>
        Html("/guidance/credential/complete", Fields(csrf, http) +
            "<label>One-time proof <input name=\"proof\" required autocomplete=\"off\"></label>" +
            "<label>New password <input name=\"password\" type=\"password\" required autocomplete=\"new-password\"></label>",
            "Set password");

    internal static async Task<IResult> Complete(HttpContext http, AuthorityData data, Passwords passwords,
        IAntiforgery csrf, AuthoritySettings settings)
    {
        if (!await IsForm(http, csrf, settings)) return Results.StatusCode(403);
        var form = await http.Request.ReadFormAsync();
        var proof = form["proof"].ToString();
        var password = form["password"].ToString();
        var correlation = Guid.NewGuid();
        CredentialAction? action = null;
        if (proof.Length == 43 && passwords.AllowsLength(password))
            action = await data.One<CredentialAction>("""
                SELECT c.ActionId,c.AccountId,c.Purpose,a.Alias FROM auth.CredentialAction c
                JOIN auth.Account a ON a.AccountId=c.AccountId
                JOIN [identity].UserAccount u ON u.AccountID=a.AccountId
                WHERE c.Digest=@digest AND c.EndedUtc IS NULL AND c.ExpiresUtc>SYSUTCDATETIME()
                  AND u.AccountStatus='UNPROVISIONED'
                  AND ((c.Purpose='ACTIVATE' AND a.State='PENDING') OR (c.Purpose='RECOVER' AND a.State='ACTIVE'))
                """, new { digest = SHA256.HashData(Encoding.ASCII.GetBytes(proof)) });
        if (action is null || !passwords.AllowsCredential(action.Alias, password))
        {
            await data.Audit("credential_refused", correlation);
            return Results.Json(new { code = "invalid_credential_action" }, statusCode: 400);
        }

        var hash = passwords.Hash(password);
        await data.Execute("EXEC auth.CompleteCredentialAction @AccountId=@AccountId,@hash=@hash;", new { action.AccountId, hash });
        await AuthorityOperator.RevokeAccount(data, action.AccountId);
        await data.Audit(action.Purpose == "ACTIVATE" ? "credential_activated" : "credential_recovered",
            correlation, action.AccountId);
        return Results.NoContent();
    }

    internal static async Task<IResult> Revoke(HttpContext http, AuthorityData data, IOpenIddictApplicationManager applications)
    {
        if (!System.Net.Http.Headers.AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization, out var header)
            || header.Scheme != "Basic" || header.Parameter is null) return Results.Unauthorized();
        string basic;
        try { basic = Encoding.UTF8.GetString(Convert.FromBase64String(header.Parameter)); }
        catch (FormatException) { return Results.Unauthorized(); }
        var pair = basic.Split(':', 2);
        if (pair.Length != 2 || Audience(pair[0]) is not { } audience ||
            await applications.FindByClientIdAsync(pair[0]) is not { } client ||
            !await applications.ValidateClientSecretAsync(client, pair[1]))
            return Results.Unauthorized();
        if (await http.Request.ReadFromJsonAsync<Revocation>() is not { } body || body.SessionId == Guid.Empty)
            return Results.BadRequest();
        var grant = await data.GetGrant(body.SessionId, audience);
        if (grant is null || grant.ClientId != pair[0]) return Results.NotFound();
        await data.Revoke(body.SessionId);
        await data.Audit("session_revoked", Guid.NewGuid(), session: body.SessionId);
        return Results.NoContent();
    }

    internal static async Task<IResult> SignOut(HttpContext http, AuthorityData data,
        IAntiforgery csrf, AuthoritySettings settings)
    {
        if (!await IsForm(http, csrf, settings)) return Results.StatusCode(403);
        if (await CookieSession(http, data) is { } session)
        {
            await data.Revoke(session.SessionId);
            await data.Audit("logout", Guid.NewGuid(), session.AccountId, session.SessionId);
        }
        await http.SignOutAsync(AuthorityHost.Cookie);
        return Results.NoContent();
    }

    private static async Task<Session?> CookieSession(HttpContext http, AuthorityData data)
    {
        var auth = await http.AuthenticateAsync(AuthorityHost.Cookie);
        return Guid.TryParse(auth.Principal?.FindFirstValue(SessionClaim), out var sid) ? await data.GetSession(sid) : null;
    }

    private static async Task<bool> IsForm(HttpContext http, IAntiforgery csrf, AuthoritySettings settings)
    {
        if (http.Request.Headers.Origin != settings.Issuer.GetLeftPart(UriPartial.Authority) ||
            !http.Request.HasFormContentType) return false;
        try { await csrf.ValidateRequestAsync(http); return true; }
        catch (AntiforgeryValidationException) { return false; }
    }

    private static string Fields(IAntiforgery csrf, HttpContext http)
    {
        var tokens = csrf.GetAndStoreTokens(http);
        return Hidden(tokens.FormFieldName, tokens.RequestToken!);
    }
    private static string Hidden(string name, string value) =>
        $"<input type=\"hidden\" name=\"{WebUtility.HtmlEncode(name)}\" value=\"{WebUtility.HtmlEncode(value)}\">";
    private static IResult Html(string action, string fields, string label) => Results.Content(
        $"<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>{label}</title>" +
        $"<form method=\"post\" action=\"{action}\">{fields}<button>{label}</button></form></html>",
        "text/html; charset=utf-8");
    private static IResult Reject(string code) => Results.Forbid(new AuthenticationProperties(
        new Dictionary<string, string?> { [OpenIddictServerAspNetCoreConstants.Properties.Error] = code }), [Server]);
    private static TimeSpan Min(TimeSpan left, TimeSpan right) => left < right ? left : right;
    private sealed record Revocation(Guid SessionId);
    private sealed record CredentialAction(Guid ActionId, Guid AccountId, string Purpose, string Alias);
}
