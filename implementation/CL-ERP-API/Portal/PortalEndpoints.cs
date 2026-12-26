using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CounselLink.Erp.Auth;
using CounselLink.Erp.Resource;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.SqlClient;

namespace CounselLink.Erp.Portal;

internal sealed class PortalRoute;

internal static partial class PortalEndpoints
{
    internal const string Scheme="phase5e-portal";
    private const string PendingCookie="__Host-CLPortalPending";
    private const string Handle="cl_portal_handle";

    internal static void Map(IEndpointRouteBuilder app)
    {
        var group=app.MapGroup("/guidance").WithMetadata(new PortalRoute());
        group.MapGet("/",PortalHarness.Page);
        group.MapGet("/harness.js",PortalHarness.Script);
        // Separate entry points; no SPA fallback can capture /auth, /api, issuer or unknown routes.
        group.MapGet("/erp/",(HttpContext http,PortalStore store,AuthorityData data,PortalUpstreams upstream)=>Shell(http,store,data,upstream,false));
        group.MapGet("/student/",(HttpContext http,PortalStore store,AuthorityData data,PortalUpstreams upstream)=>Shell(http,store,data,upstream,true));
        group.MapGet("/erp/{asset}",(HttpContext http,string asset)=>PortalShells.Asset(http,false,asset));
        group.MapGet("/student/{asset}",(HttpContext http,string asset)=>PortalShells.Asset(http,true,asset));
        group.MapGet("/auth/csrf",Csrf).RequireRateLimiting("credentials");
        group.MapPost("/auth/start",Start).RequireRateLimiting("credentials");
        group.MapPost("/auth/callback",Callback).RequireRateLimiting("credentials");
        group.MapGet("/auth/bootstrap",Bootstrap);
        group.MapPost("/auth/activity",Activity);
        group.MapPost("/auth/logout",Logout);
        group.MapPost("/auth/passkey/enroll/options", (HttpContext http, PortalStore store, AuthorityData data,
            PortalUpstreams upstream, IAntiforgery csrf, PrivilegedPasskeys passkeys) =>
            Passkey(http,store,data,upstream,csrf,session => passkeys.Options(http,session,true))).RequireRateLimiting("credentials");
        group.MapPost("/auth/passkey/enroll/verify", (HttpContext http, PortalStore store, AuthorityData data,
            PortalUpstreams upstream, IAntiforgery csrf, PrivilegedPasskeys passkeys, PrivilegedPasskeys.Submission input) =>
            Passkey(http,store,data,upstream,csrf,session => passkeys.Verify(http,session,input,true))).RequireRateLimiting("credentials");
        group.MapPost("/auth/step-up/options", DirectorStepUp).RequireRateLimiting("credentials");
        group.MapPost("/auth/step-up/verify", (HttpContext http, PortalStore store, AuthorityData data,
            PortalUpstreams upstream, IAntiforgery csrf, PrivilegedPasskeys passkeys, PrivilegedPasskeys.Submission input) =>
            Passkey(http,store,data,upstream,csrf,session => passkeys.Verify(http,session,input,false))).RequireRateLimiting("credentials");
        group.MapMethods("/api/{**path}",["GET","POST","PUT","DELETE"],Business);
    }

    internal static async Task Boundary(HttpContext http, RequestDelegate next)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<PortalRoute>() is null)
        {
            await next(http);
            return;
        }
        try { await next(http); }
        catch (Exception error) when (!http.Response.HasStarted && Unavailable(error))
        {
            http.Response.Clear();
            http.Response.Headers.CacheControl="no-store";
            http.Response.StatusCode=503;
            Console.Error.WriteLine($"Portal operation unavailable ({error.GetType().Name}).");
            await http.Response.WriteAsJsonAsync(new { code="portal_unavailable" });
        }
    }

    private static bool Unavailable(Exception error) => error is IOException or HttpRequestException or SqlException or
        CryptographicException or JsonException or InvalidOperationException or KeyNotFoundException or OperationCanceledException;

    private static async Task<string?> BrowserHandle(HttpContext http)
    {
        var auth=await http.AuthenticateAsync(Scheme);
        var handle=auth.Principal?.FindFirstValue(Handle);
        if (!PortalStore.ValidHandle(handle)) return null;
        http.User=auth.Principal!;
        return handle;
    }

    private const string EpochHeader="X-CL-Guidance-Epoch";

    private static bool CookieOnly(HttpContext http) =>
        !PortalShells.Enabled(http.RequestServices.GetRequiredService<IConfiguration>()) ||
        !http.Request.Headers.ContainsKey("Authorization");

    private static bool MatchEpoch(HttpContext http,string handle)
    {
        if (!CookieOnly(http)) return false;
        var supplied=http.Request.Headers[EpochHeader];
        // Keep the existing harness contract when the new shell is disabled. Once enabled,
        // all authenticated operations must be bound to the bootstrap generation.
        if (supplied.Count==0) return !PortalShells.Enabled(http.RequestServices.GetRequiredService<IConfiguration>());
        return supplied.Count==1 && string.Equals(supplied[0],PortalStore.BrowserEpoch(handle),StringComparison.Ordinal);
    }

    private static async Task<IResult> Shell(HttpContext http,PortalStore store,AuthorityData data,PortalUpstreams upstream,bool student)
    {
        if (!PortalShells.Enabled(http.RequestServices.GetRequiredService<IConfiguration>())) return Results.NotFound();
        if (!SameOrigin(http,upstream,false) || !CookieOnly(http) || http.Request.QueryString.HasValue) return Results.StatusCode(403);
        var handle=await BrowserHandle(http);
        if (handle is null) return Redirect(http,"/guidance/");
        return await WithTicket(store,handle,async ticket=>
        {
            if (!await Live(ticket,data)) return await Close(http,store,handle,ticket,data,401);
            if (ticket!.Student!=student) return Redirect(http,"/guidance/");
            var canonical=student ? "/guidance/student/" : "/guidance/erp/";
            if (http.Request.Path.Value!=canonical) return Redirect(http,canonical);
            return PortalShells.Index(http,student);
        });
    }

    private static bool SameOrigin(HttpContext http, PortalUpstreams upstream, bool requireOrigin)
    {
        var origins=http.Request.Headers.Origin;
        var site=http.Request.Headers["Sec-Fetch-Site"];
        return (site.Count==0 || site.Count==1 && site[0] is "none" or "same-origin") &&
            (origins.Count==0 && !requireOrigin || origins.Count==1 && origins[0]==upstream.Origin);
    }

    private static async Task<bool> CheckCsrf(HttpContext http, IAntiforgery csrf, PortalUpstreams upstream)
    {
        if (!SameOrigin(http,upstream,true)) return false;
        try { await csrf.ValidateRequestAsync(http); return true; }
        catch (AntiforgeryValidationException) { return false; }
    }

    private static async Task<IResult> Csrf(HttpContext http, IAntiforgery csrf, PortalUpstreams upstream)
    {
        if (!SameOrigin(http,upstream,false)) return Results.StatusCode(403);
        await BrowserHandle(http);
        return Results.Ok(new { csrfToken=csrf.GetAndStoreTokens(http).RequestToken });
    }

    private static async Task<IResult> Start(HttpContext http, IAntiforgery csrf, PortalUpstreams upstream,
        PortalStore store, AuthorityData data)
    {
        var oldHandle=await BrowserHandle(http);
        if (!http.Request.HasFormContentType || !await CheckCsrf(http,csrf,upstream)) return Results.StatusCode(403);
        var form=await http.Request.ReadFormAsync();
        if (form.Keys.Any(key => key is not ("rememberMe" or "__RequestVerificationToken"))) return Results.BadRequest();
        if (oldHandle is not null)
        {
            var closed=await WithTicket(store,oldHandle,async ticket=>await Close(http,store,oldHandle,ticket,data));
            if (closed is IStatusCodeHttpResult { StatusCode:503 }) return closed;
        }
        await using (var tx=await data.Begin())
        {
            var issuer=await IssuerSession(http,data);
            if (issuer is not null) await data.Revoke(issuer.SessionId);
            await tx.CommitAsync();
        }
        await http.SignOutAsync(AuthorityHost.Cookie);
        if (http.Request.Cookies[PendingCookie] is { } old && PortalStore.ValidHandle(old))
            await WithTicket(store,old,async ticket => await Close(http,store,old,ticket,data));
        var handle=PortalStore.NewHandle();
        var flowDeadline=DateTime.UtcNow.AddMinutes(5);
        var ticket=new PortalTicket { Remember=form["rememberMe"].ToString() is "1" or "true" or "on",
            DeadlineUtc=flowDeadline,FlowExpiresUtc=flowDeadline };
        var redirect=NewChallenge(upstream,ticket,true);
        store.Write(handle,ticket);
        http.Response.Cookies.Append(PendingCookie,handle,PendingOptions());
        return Redirect(http,redirect);
    }

    internal static async Task<bool?> Remember(HttpContext http, string state)
    {
        if (http.Request.Cookies[PendingCookie] is not { } handle || !PortalStore.ValidHandle(handle)) return null;
        var store=http.RequestServices.GetRequiredService<PortalStore>();
        var mutex=store.Lock(handle);
        // The issuer already holds its transaction. Do not wait on a callback redeeming a code.
        if (!await mutex.WaitAsync(0)) return null;
        try
        {
            var ticket=store.Read(handle);
            return ticket is { Blocked:false, InFlight:false, Erp:null } && ticket.State==state &&
                ticket.DeadlineUtc>DateTime.UtcNow ? ticket.Remember : null;
        }
        finally { mutex.Release(); }
    }

    private static async Task<IResult> Callback(HttpContext http,PortalStore store, PortalUpstreams upstream, AuthorityData data)
    {
        if (!SameOrigin(http,upstream,true) || !http.Request.HasFormContentType ||
            http.Request.Cookies[PendingCookie] is not { } handle || !PortalStore.ValidHandle(handle)) return Results.StatusCode(403);
        var form=await http.Request.ReadFormAsync();
        return await WithTicket(store,handle,async ticket =>
        {
            if (ticket is null || ticket.State is null || form["state"].Count!=1 || form["state"][0]!=ticket.State)
                return Results.StatusCode(403);
            if (ticket.InFlight || ticket.Blocked || ticket.FlowExpiresUtc<=DateTime.UtcNow || ticket.DeadlineUtc<=DateTime.UtcNow)
                return await Close(http,store,handle,ticket,data,401);
            // Persist state consumption and its issuer binding before the outgoing exchange.
            Session? issuer;
            await using (var tx=await data.Begin())
            {
                issuer=await IssuerSession(http,data);
                await tx.CommitAsync();
            }
            if (issuer is null || ticket.IssuerSession!=Guid.Empty && ticket.IssuerSession!=issuer.SessionId)
                return await Close(http,store,handle,ticket,data,401);
            ticket.IssuerSession=issuer.SessionId;
            ticket.Account=issuer.AccountId;
            ticket.Alias=issuer.Alias;
            ticket.Student=issuer.StudentId is not null;
            ticket.DeadlineUtc=DateTime.SpecifyKind(issuer.DeadlineUtc,DateTimeKind.Utc);
            ticket.State=null;
            ticket.InFlight=true;
            store.Write(handle,ticket);
            if (form["code"].Count!=1 || form["code"][0] is not { Length: >0 and <=8192 } code)
                return await Close(http,store,handle,ticket,data,401);
            var first=ticket.Erp is null;
            PortalGrant? grant;
            try { grant=await upstream.Exchange(first,ticket,code,false,http.RequestAborted); }
            catch (Exception ex) when (Unavailable(ex)) { return await Close(http,store,handle,ticket,data,503); }
            if (grant is null) return await Close(http,store,handle,ticket,data,401);

            ticket.InFlight=false;
            if (first)
            {
                ticket.Erp=grant;
                var redirect=NewChallenge(upstream,ticket,false);
                store.Write(handle,ticket);
                return Redirect(http,redirect);
            }
            ticket.Counseling=grant;
            ticket.Nonce=null;
            ticket.Verifier=null;
            var fresh=PortalStore.NewHandle();
            store.Write(fresh,ticket);
            store.Delete(handle);
            http.Response.Cookies.Delete(PendingCookie,PendingOptions());
            var principal=new ClaimsPrincipal(new ClaimsIdentity([new Claim(Handle,fresh),new Claim(ClaimTypes.NameIdentifier,fresh)],Scheme));
            await http.SignInAsync(Scheme,principal,new AuthenticationProperties { IsPersistent=ticket.Remember,ExpiresUtc=ticket.DeadlineUtc });
            return Redirect(http,"/guidance/");
        });
    }

    private static string NewChallenge(PortalUpstreams upstream,PortalTicket ticket,bool first)
    {
        ticket.State=PortalStore.NewHandle();
        ticket.Nonce=PortalStore.NewHandle();
        ticket.Verifier=WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var audience=first ? AuthorityHost.ErpAudience : AuthorityHost.CounselingAudience;
        return QueryHelpers.AddQueryString("/connect/authorize",new Dictionary<string,string?>
        {
            ["client_id"]=PortalUpstreams.ClientId(first),["redirect_uri"]=upstream.RedirectUri,
            ["response_type"]="code",["response_mode"]="form_post",["scope"]="openid offline_access "+audience,
            ["code_challenge"]=WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(ticket.Verifier))),
            ["code_challenge_method"]="S256",["nonce"]=ticket.Nonce,["state"]=ticket.State
        });
    }

    private static async Task<Session?> IssuerSession(HttpContext http,AuthorityData data)
    {
        var auth=await http.AuthenticateAsync(AuthorityHost.Cookie);
        return Guid.TryParseExact(auth.Principal?.FindFirstValue(AuthorityHost.SessionClaim),"D",out var id)
            ? await data.GetSession(id) : null;
    }

    private static async Task<IResult> Logout(HttpContext http, PortalStore store, AuthorityData data,
        IAntiforgery csrf, PortalUpstreams upstream)
    {
        var handle=await BrowserHandle(http);
        if (!await CheckCsrf(http,csrf,upstream)) return Results.StatusCode(403);
        if (handle is not null && !MatchEpoch(http,handle)) return Results.Unauthorized();
        return handle is null ? Results.NoContent() : await WithTicket(store,handle,ticket=>Close(http,store,handle,ticket,data));
    }

    private static async Task<IResult> Close(HttpContext http, PortalStore store,string handle, PortalTicket? ticket,
        AuthorityData data,int status=204)
    {
        if (ticket is not null)
        {
            ticket.Blocked=true;
            ticket.Erp=null;
            ticket.Counseling=null;
            ticket.State=null;
            ticket.Nonce=null;
            ticket.Verifier=null;
            store.Write(handle,ticket);
        }
        await http.SignOutAsync(Scheme);
        await http.SignOutAsync(AuthorityHost.Cookie);
        http.Response.Cookies.Delete(PendingCookie,PendingOptions());
        if (ticket is { IssuerSession:var sid } && sid!=Guid.Empty)
        {
            try
            {
                await using var tx=await data.Begin();
                await data.Revoke(sid);
                await data.Audit("portal_session_closed",Guid.NewGuid(),ticket.Account,sid);
                await tx.CommitAsync();
            }
            catch (Exception ex) when (Unavailable(ex)) { return Results.Json(new { code="logout_unconfirmed" },statusCode:503); }
        }
        store.Delete(handle);
        return Results.StatusCode(status);
    }

    private static async Task<IResult> Activity(HttpContext http, PortalStore store, AuthorityData data,
        IAntiforgery csrf, PortalUpstreams upstream)
    {
        var handle=await BrowserHandle(http);
        if (handle is null || !MatchEpoch(http,handle)) return Results.Unauthorized();
        if (!await CheckCsrf(http,csrf,upstream)) return Results.StatusCode(403);
        return await WithTicket(store,handle,async ticket =>
        {
            if (!await Live(ticket,data)) return await Close(http,store,handle,ticket,data,401);
            await using var tx=await data.Begin();
            if (await data.GetSession(ticket!.IssuerSession) is null) return Results.Unauthorized();
            await data.Execute("EXEC auth.TouchAuthoritySession @SessionId=@IssuerSession;",new { ticket.IssuerSession });
            await tx.CommitAsync();
            return Results.NoContent();
        });
    }

    private static async Task<bool> Live(PortalTicket? ticket, AuthorityData data)
    {
        if (ticket is not { Blocked:false, InFlight:false, Erp:not null, Counseling:not null } || ticket.DeadlineUtc<=DateTime.UtcNow) return false;
        await using var tx=await data.Begin();
        var live=await data.GetSession(ticket.IssuerSession);
        await tx.CommitAsync();
        return live is not null && live.AccountId==ticket.Account && live.Alias==ticket.Alias && (live.StudentId is not null)==ticket.Student;
    }

    private static async Task<IResult> Passkey(HttpContext http, PortalStore store, AuthorityData data, PortalUpstreams upstream,
        IAntiforgery csrf, Func<Session,Task<IResult>> operation)
    {
        var handle = await BrowserHandle(http);
        if (handle is null || !MatchEpoch(http,handle)) return Results.Unauthorized();
        if (!await CheckCsrf(http,csrf,upstream)) return Results.StatusCode(403);
        if (http.Request.QueryString.HasValue) return Results.BadRequest();
        return await WithTicket(store,handle,async ticket =>
        {
            if (ticket is not { Blocked:false, InFlight:false, Erp:not null, Counseling:not null } ||
                ticket.DeadlineUtc <= DateTime.UtcNow) return Results.Unauthorized();
            await using var tx = await data.Begin();
            var session = await IssuerSession(http,data);
            if (session is null || session.SessionId!=ticket.IssuerSession || session.AccountId!=ticket.Account ||
                session.Alias!=ticket.Alias) return Results.Unauthorized();
            if (session.EmployeeId is null || ticket.Student) return Results.StatusCode(403);
            var result = await operation(session);
            await tx.CommitAsync();
            return result;
        });
    }

    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    private sealed record StepUpSelection(Guid PreviewId,string? Password=null);

    private static async Task<IResult> DirectorStepUp(HttpContext http, PortalStore store, AuthorityData data,
        PortalUpstreams upstream, IAntiforgery csrf, PrivilegedPasskeys passkeys,Passwords passwords,StepUpSelection selection)
    {
        var handle=await BrowserHandle(http);
        if (handle is null || !MatchEpoch(http,handle)) return Results.Unauthorized();
        if (!await CheckCsrf(http,csrf,upstream)) return Results.StatusCode(403);
        if (selection.PreviewId==Guid.Empty || http.Request.QueryString.HasValue) return Results.BadRequest();
        return await WithTicket(store,handle,async ticket =>
        {
            if (ticket is not { Student:false,Alias:"EMP0303" or "EMP0304" or "EMP0305" or "EMP0306" or "EMP0307" } ||
                !await Live(ticket,data)) return Results.Unauthorized();
            var grant=await Fresh(http,store,handle,ticket,upstream,false);
            if (grant is null) return await Close(http,store,handle,ticket,data,401);
            // CL may call the issuer to check the live actor and ERP facts.
            // This request must precede the local issuer transaction.
            var (command,conflict)=await upstream.DirectorPreview(grant.AccessToken,selection.PreviewId,
                DirectorPhase26Conflicts.Enabled(http),http.RequestAborted);
            if (conflict is not null) return Results.Json(new { code=conflict },statusCode:409);
            if (command is null || !command.Valid()) return Results.StatusCode(403);
            await using var tx=await data.Begin();
            var session=await IssuerSession(http,data);
            if (session is null || session.SessionId!=ticket.IssuerSession || session.AccountId!=ticket.Account ||
                session.EmployeeId!=ticket.Alias) return Results.Unauthorized();
            if (command.Operation=="execute_confirmed_transfer" ||
                ticket.Alias=="EMP0307" && PortalShells.Enabled(http.RequestServices.GetRequiredService<IConfiguration>()))
            {
                if (ticket.Alias!="EMP0307" || selection.Password is not { Length:>0 and <=256 })
                    return Results.StatusCode(403);
                var account=await data.GetAccount(session.Alias);
                if (passwords.Verify(account?.PasswordHash,selection.Password)==Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed ||
                    account is not { State:"ACTIVE" } || account.AccountId!=session.AccountId)
                    return Results.StatusCode(403);
            }
            else if (selection.Password is not null) return Results.BadRequest();
            var result=await passkeys.Options(http,session,false,command);
            await tx.CommitAsync();
            return result;
        });
    }

    private static async Task<PortalGrant?> Fresh(HttpContext http,PortalStore store,string handle,PortalTicket ticket,
        PortalUpstreams upstream,bool toErp)
    {
        var grant=(toErp ? ticket.Erp : ticket.Counseling)!;
        if (grant.ExpiresUtc>DateTime.UtcNow.AddSeconds(30)) return grant;
        ticket.InFlight=true;
        store.Write(handle,ticket);
        var replacement=await upstream.Exchange(toErp,ticket,grant.RefreshToken,true,http.RequestAborted);
        if (replacement is null) return null;
        if (toErp) ticket.Erp=replacement; else ticket.Counseling=replacement;
        ticket.InFlight=false;
        store.Write(handle,ticket);
        return replacement;
    }

    private static async Task<IResult> Bootstrap(HttpContext http,PortalStore store,AuthorityData data,PortalUpstreams upstream,IAntiforgery csrf)
    {
        if (!SameOrigin(http,upstream,false) || !CookieOnly(http)) return Results.StatusCode(403);
        var handle=await BrowserHandle(http);
        if (handle is null || http.Request.QueryString.HasValue) return Results.Unauthorized();
        return await WithTicket(store,handle,async ticket =>
        {
            if (!await Live(ticket,data)) return await Close(http,store,handle,ticket,data,401);
            PortalGrant? erp, counseling;
            try
            {
                erp=await Fresh(http,store,handle,ticket!,upstream,true);
                counseling=erp is null ? null : await Fresh(http,store,handle,ticket!,upstream,false);
            }
            catch (Exception ex) when (Unavailable(ex)) { return await Close(http,store,handle,ticket,data,503); }
            if (erp is null || counseling is null) return await Close(http,store,handle,ticket,data,401);
            return await PortalBootstrap.Read(http,ticket!,erp,counseling,upstream,csrf,handle);
        });
    }

    private static async Task<IResult> Business(HttpContext http,PortalStore store,AuthorityData data,PortalUpstreams upstream,IAntiforgery csrf)
    {
        var handle=await BrowserHandle(http);
        if (handle is null || !MatchEpoch(http,handle)) return Results.Unauthorized();
        var isGet=HttpMethods.IsGet(http.Request.Method);
        if (!SameOrigin(http,upstream,!isGet) || !isGet && !await CheckCsrf(http,csrf,upstream)) return Results.StatusCode(403);
        if (http.Request.Path.Value is "/guidance/api/counseling/api/director/v1/work-items" or
            "/guidance/api/counseling/api/director/v1/confirmed-work-items" or
            "/guidance/api/counseling/api/director/v1/active-cases" or
            "/guidance/api/counseling/api/director/v1/confirmed-transfer-destinations" or
            "/guidance/api/counseling/api/director/v1/confirmed-transfers" or
            "/guidance/api/counseling/api/confirmed-transfers/v2/notifications")
            http.Response.Headers.CacheControl="no-store";
        if (PortalRoutes.Select(http.Request,protectedPortal:true) is not { } forwarding) return Results.NotFound();
        var body=!forwarding.Erp && (forwarding.Path.StartsWith("api/director/v1/commands/",StringComparison.Ordinal) ||
                                   forwarding.Path.StartsWith("api/clinical/v1/commands/",StringComparison.Ordinal))
            ? (Accepted:http.Request.ContentLength is null or 0 && !http.Request.Headers.ContainsKey("Transfer-Encoding"),Payload:(byte[]?)null)
            : await PortalRoutes.Body(http.Request);
        if (!body.Accepted) return Results.BadRequest();
        return await WithTicket(store,handle,async ticket =>
        {
            if (!await Live(ticket,data)) return await Close(http,store,handle,ticket,data,401);
            PortalGrant? grant;
            try { grant=await Fresh(http,store,handle,ticket!,upstream,forwarding.Erp); }
            catch (Exception ex) when (Unavailable(ex)) { return await Close(http,store,handle,ticket,data,503); }
            if (grant is null) return await Close(http,store,handle,ticket,data,401);
            using var result=await upstream.Forward(forwarding.Erp,forwarding.Path,new HttpMethod(http.Request.Method),grant.AccessToken,body.Payload,http.RequestAborted);
            var status=(int)result.StatusCode;
            if (status==401) return await Close(http,store,handle,ticket,data,401);
            if (status is >=200 and <300 || forwarding.Bes && status==501)
            {
                if (status==204) return Results.NoContent();
                var json=JsonDocument.Parse(await result.Content.ReadAsStringAsync(http.RequestAborted));
                using (json) return Results.Json(json.RootElement.Clone(),statusCode:status);
            }
            if (status==409 && !isGet && !forwarding.Erp &&
                (forwarding.Path=="api/director/v1/previews" || forwarding.Path.StartsWith("api/director/v1/commands/",StringComparison.Ordinal)) &&
                DirectorPhase26Conflicts.Enabled(http) &&
                await DirectorPhase26Conflicts.Read(result.Content,http.RequestAborted) is { } conflict)
                return Results.Json(new { code=conflict },statusCode:409);
            if (status is not (400 or 403 or 404 or 409 or 429 or 503)) status=503;
            return Results.Json(new { code=status==503 && !isGet ? "outcome_uncertain" : "request_refused" },statusCode:status);
        });
    }

    private static async Task<IResult> WithTicket(PortalStore store,string handle, Func<PortalTicket?,Task<IResult>> run)
    {
        var mutex=store.Lock(handle);
        await mutex.WaitAsync();
        try { return await run(store.Read(handle)); }
        finally { mutex.Release(); }
    }

    private static CookieOptions PendingOptions() => new()
    { Secure=true,HttpOnly=true,SameSite=SameSiteMode.Lax,Path="/",IsEssential=true };

    private static IResult Redirect(HttpContext http,string location)
    {
        http.Response.Headers.Location=location;
        return Results.StatusCode(303);
    }
}
