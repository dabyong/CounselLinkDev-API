using System.Text.Encodings.Web;
using CounselLink.Erp.Auth;
using CounselLink.Erp.Resource;
using CounselLink.Hosting;
using Microsoft.AspNetCore.Antiforgery;

internal static class SimpleLogin
{
    internal const string BrowserSession = "__Host-CLSynthetic";
    private static readonly CookieOptions Cookie = new()
    {
        Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/"
    };

    internal static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/Auth/UserLogin", Login).RequireRateLimiting("credentials");
        app.MapPost("/api/Auth/Login", Login).RequireRateLimiting("credentials");
        app.MapGet("/api/Auth/UserInfo", Identity);
        app.MapPost("/api/Auth/Logout", Logout);
        app.MapPost("/api/Auth/ConfirmDirector", Confirm).RequireRateLimiting("credentials");
        app.MapGet("/guidance/", Guidance);
        app.MapGet("/guidance/sign-in", () => Results.LocalRedirect("/guidance/"));
        app.MapPost("/guidance/sign-in", FormLogin).RequireRateLimiting("credentials");
        app.MapPost("/guidance/sign-out", FormLogout);
        app.MapGet("/guidance/credential", AuthorityEndpoints.CredentialForm);
        app.MapPost("/guidance/credential/complete", Complete).RequireRateLimiting("credentials");
    }

    private static async Task<IResult> Login(LoginInput input, SimpleSessions sessions, AuthorityData data)
    {
        var signed = await sessions.Login(input.Username, input.Password, data);
        return signed is { } result
            ? Results.Ok(new { data = new { isSuccess = true, accessToken = result.Token, tokenType = "Bearer",
                expiresAt = result.Session.DeadlineUtc, idNumber = result.Session.StudentId,
                employeeId = result.Session.EmployeeId } })
            : Results.Json(new { data = new { isSuccess = false, statusCode = 401, errorMessage = "Invalid credentials." } },
                statusCode: 401);
    }

    private static async Task<IResult> Identity(HttpContext context, ResourceIdentity identity)
    {
        var actor = await identity.Authenticate(ResourceIdentity.Bearer(context.Request), AuthorityHost.ErpAudience);
        return actor is null ? Results.Unauthorized() : Results.Ok(new { data = new
        {
            accountId = actor.Subject, username = actor.Id,
            idNumber = actor.Student ? actor.Id : null, employeeId = actor.Student ? null : actor.Id,
            identityKind = actor.Student ? "student" : "employee"
        } });
    }

    private static async Task<IResult> Confirm(ConfirmInput input, HttpContext context, ResourceIdentity identity,
        SimpleSessions sessions, AuthorityData data)
    {
        var actor = await identity.Authenticate(ResourceIdentity.Bearer(context.Request), AuthorityHost.ErpAudience);
        if (actor is null) return Results.Unauthorized();
        return await sessions.Confirm(actor, input.PreviewId, input.Password, data) ? Results.NoContent() : Results.StatusCode(403);
    }

    private static async Task<IResult> Logout(HttpContext context, ResourceIdentity identity, AuthorityData data)
    {
        var actor = await identity.Authenticate(ResourceIdentity.Bearer(context.Request), AuthorityHost.ErpAudience);
        if (actor is null) return Results.Unauthorized();
        await Revoke(actor, data);
        if (context.RequestServices.GetService<LegacyDirectorPortal>() is { } portal)
            await portal.Revoke(actor.SessionId);
        return Results.NoContent();
    }

    private static async Task Revoke(ErpActor actor, AuthorityData data)
    {
        await using var tx = await data.Begin();
        await data.Revoke(actor.SessionId);
        await data.Audit("logout", Guid.NewGuid(), actor.Subject, actor.SessionId);
        await tx.CommitAsync();
    }

    private static async Task<IResult> Guidance(HttpContext http, IAntiforgery antiforgery, ResourceIdentity identity)
    {
        var tokenValue = antiforgery.GetAndStoreTokens(http).RequestToken ?? "";
        var token = HtmlEncoder.Default.Encode(tokenValue);
        var field = $"<input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"{token}\">";
        var actor = await identity.Authenticate(http.Request.Cookies[BrowserSession], AuthorityHost.ErpAudience);
        var form = actor is null
            ? $"<form method=\"post\" action=\"/guidance/sign-in\">{field}<label>Username <input name=\"username\" autocomplete=\"username\" required></label><label>Password <input type=\"password\" name=\"password\" autocomplete=\"current-password\" required></label><button>Sign in</button></form>"
            : $"<p>Signed in as {HtmlEncoder.Default.Encode(actor.Id)}.</p><form method=\"post\" action=\"/guidance/sign-out\">{field}<button>Sign out</button></form>";
        return Results.Content("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>CounselLink Guidance</title><h1>CounselLink Guidance</h1>" +
            form + "<p><a href=\"/swagger/\">API documentation</a></p></html>", "text/html; charset=utf-8");
    }

    private static async Task<IResult> FormLogin(HttpContext http, IAntiforgery antiforgery, SimpleSessions sessions,
        ResourceIdentity identity, AuthorityData data)
    {
        if (!await CheckForm(http, antiforgery)) return Results.StatusCode(403);
        var form = await http.Request.ReadFormAsync();
        var signed = await sessions.Login(form["username"], form["password"], data);
        if (signed is null) return Results.Unauthorized();
        var previous = await identity.Authenticate(http.Request.Cookies[BrowserSession], AuthorityHost.ErpAudience);
        if (previous is not null) await Revoke(previous, data);
        http.Response.Cookies.Append(BrowserSession, signed.Value.Token, Cookie);
        return Results.LocalRedirect("/guidance/");
    }

    private static async Task<IResult> FormLogout(HttpContext http, IAntiforgery antiforgery,
        ResourceIdentity identity, AuthorityData data)
    {
        if (!await CheckForm(http, antiforgery)) return Results.StatusCode(403);
        var actor = await identity.Authenticate(http.Request.Cookies[BrowserSession], AuthorityHost.ErpAudience);
        if (actor is not null) await Revoke(actor, data);
        http.Response.Cookies.Delete(BrowserSession, Cookie);
        return Results.LocalRedirect("/guidance/");
    }

    private static async Task<IResult> Complete(HttpContext http, AuthorityData data, Passwords passwords,
        IAntiforgery antiforgery, AuthoritySettings settings)
    {
        await using var tx = await data.Begin();
        var result = await AuthorityEndpoints.Complete(http, data, passwords, antiforgery, settings);
        await tx.CommitAsync();
        return result;
    }

    private static async Task<bool> CheckForm(HttpContext http, IAntiforgery antiforgery)
    {
        if (!http.Request.HasFormContentType || http.Request.Headers.Origin.Count != 1 ||
            http.Request.Headers.Origin[0] != HostedStage.Origin) return false;
        try { await antiforgery.ValidateRequestAsync(http); return true; }
        catch (AntiforgeryValidationException) { return false; }
    }

    internal sealed record LoginInput(string? Username, string? Password);
    internal sealed record ConfirmInput(Guid PreviewId, string? Password);
}
