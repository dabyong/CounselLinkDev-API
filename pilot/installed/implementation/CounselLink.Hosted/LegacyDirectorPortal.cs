using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using CounselLink.DirectorIntegration;
using CounselLink.Erp.Auth;
using CounselLink.Erp.Portal;
using CounselLink.Erp.Resource;

internal sealed partial class LegacyDirectorPortal
{
    private const string BrowserOrigin = "http://localhost:4900";
    private const string PortalOrigin = "https://localhost:54914";
    private const string WorkloadPath = "/internal/erp/director-integration/";
    private const string WorkloadHeader = "X-CL-Director-Workload";
    private static readonly Uri Portal = new(PortalOrigin);
    private readonly ConcurrentDictionary<Guid, Connection> connections = new();
    private readonly SemaphoreSlim gate = new(1);
    private readonly string signingPem;
    private readonly string workload;
    private readonly byte[] pin;
    private readonly DirectorBridgeExchange exchange = new(TimeProvider.System, new());

    internal LegacyDirectorPortal(IConfiguration config)
    {
        signingPem = File.ReadAllText(config["DirectorIntegration:SigningKeyFile"] ??
            throw new InvalidOperationException("Director integration signing key is required."));
        workload = config["DirectorIntegration:WorkloadSecret"] ??
            throw new InvalidOperationException("Director integration workload credential is required.");
        pin = Convert.FromHexString(config["DirectorIntegration:PortalTlsSha256"] ?? "");
        if (pin.Length != 32 || workload.Length != 64 || !workload.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("Director integration protected connection refused.");
        using var verifyKey = ECDsa.Create();
        verifyKey.ImportFromPem(signingPem);
        _ = verifyKey.ExportParameters(true);
        if (verifyKey.KeySize != 256) throw new InvalidOperationException("Director integration requires P-256.");
    }

    internal static void Map(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/director-integration");
        group.MapGet("/role", (HttpContext http, LegacyDirectorBridgeIssuer issuer) =>
            ReadRole(http, issuer));
        group.MapGet("/bootstrap", (HttpContext http, LegacyDirectorPortal portal, SimpleSessions sessions,
            AuthorityData data, LegacyDirectorBridgeIssuer issuer) => portal.Bootstrap(http, sessions, data, issuer));
        group.MapPost("/confirmation/receipt", (HttpContext http, LegacyDirectorPortal portal,
            SimpleSessions sessions, AuthorityData data) =>
            portal.Forward(http, "confirmation/receipt", sessions, data)).RequireRateLimiting("credentials");
        group.MapMethods("/{**route}", ["GET", "POST"], (HttpContext http, string route,
            LegacyDirectorPortal portal, SimpleSessions sessions, AuthorityData data) =>
            portal.Forward(http, route, sessions, data));
    }

    private static bool BrowserRequest(HttpContext http)
    {
        var origin = http.Request.Headers.Origin;
        var site = http.Request.Headers["Sec-Fetch-Site"];
        return http.Connection.LocalIpAddress is { } local && IPAddress.IsLoopback(local) &&
            http.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote) &&
            (origin.Count == 0 && HttpMethods.IsGet(http.Request.Method) || origin.Count == 1 && origin[0] == BrowserOrigin) &&
            (site.Count == 0 || site.Count == 1 && site[0] == "same-origin");
    }

    private static async Task<IResult> ReadRole(HttpContext http, LegacyDirectorBridgeIssuer issuer)
    {
        if (!BrowserRequest(http) || http.Request.QueryString.HasValue)
            return Deny(403);
        return await issuer.CanOpen(ResourceIdentity.Bearer(http.Request), http.RequestAborted)
            ? Results.Ok(new { role = "director" }) : Deny(403);
    }

    private async Task<IResult> Bootstrap(HttpContext http, SimpleSessions sessions, AuthorityData data,
        LegacyDirectorBridgeIssuer issuer)
    {
        if (!BrowserRequest(http) || http.Request.QueryString.HasValue) return Deny(403);
        var bearer = ResourceIdentity.Bearer(http.Request);
        await gate.WaitAsync(http.RequestAborted);
        try
        {
            var actor = await sessions.ValidateBridgeSource(bearer, data);
            if (actor is null) return Deny(403);
            foreach (var entry in connections)
            {
                if (entry.Value.Expires <= DateTimeOffset.UtcNow && connections.TryRemove(entry))
                    await Close(entry.Value, http.RequestAborted);
            }
            if (connections.TryGetValue(actor.LegacySession, out var existing))
                return await ReadBootstrap(existing, actor, http.RequestAborted);
            if (connections.Count >= 64) return Deny(429);

            var connection = CreateConnection();
            var accepted = false;
            try
            {
                await Establish(connection, bearer!, issuer, http.RequestAborted);
                var result = await ReadBootstrap(connection, actor, http.RequestAborted);
                if (connection.Epoch is null) return result;
                connections[actor.LegacySession] = connection;
                // Logout can occur while the protected handshake runs. Publish the
                // connection first so logout can find it, then revalidate the source.
                if (await sessions.ValidateBridgeSource(bearer, data) is null)
                {
                    connections.TryRemove(actor.LegacySession, out _);
                    return Deny(401);
                }
                accepted = true;
                return result;
            }
            finally
            {
                if (!accepted) await Close(connection, CancellationToken.None);
            }
        }
        catch (BridgeRefused error) { return Deny(error.Status); }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidDataException)
        {
            return Deny(503);
        }
        finally { gate.Release(); }
    }

    private async Task Establish(Connection connection, string bearer, LegacyDirectorBridgeIssuer issuer, CancellationToken ct)
    {
        using var challengeResponse = await Workload(connection, "challenge", null, ct);
        Require(challengeResponse, HttpStatusCode.OK);
        var challenge = (await challengeResponse.Content.ReadFromJsonAsync<Challenge>(ct))?.Value ?? Guid.Empty;
        using var signing = ECDsa.Create();
        signing.ImportFromPem(signingPem);
        var assertion = challenge == Guid.Empty ? null : await issuer.Issue(bearer, challenge, signing, exchange, ct);
        if (assertion is null) throw new BridgeRefused(403);

        using var csrfResponse = await connection.Client.GetAsync("/guidance/auth/csrf", ct);
        Require(csrfResponse, HttpStatusCode.OK);
        using var csrfDoc = JsonDocument.Parse(await csrfResponse.Content.ReadAsStringAsync(ct));
        var csrf = csrfDoc.RootElement.GetProperty("csrfToken").GetString() ?? throw new InvalidDataException();
        using var start = await PortalPost(connection, "/guidance/auth/start",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = csrf }), csrf, ct);
        var authorization = Next(start, "/connect/authorize");
        using var exchanged = await Workload(connection, "exchange", new { assertion }, ct);
        Require(exchanged, HttpStatusCode.NoContent);

        for (var grant = 0; grant < 2; grant++)
        {
            using var response = await connection.Client.GetAsync(authorization, ct);
            Require(response, HttpStatusCode.OK);
            var form = await response.Content.ReadAsStringAsync(ct);
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match item in AuthorizationField().Matches(form))
            {
                if (!fields.TryAdd(item.Groups["name"].Value, WebUtility.HtmlDecode(item.Groups["value"].Value)))
                    throw new InvalidDataException("Duplicate authorization response field.");
            }
            if (!fields.TryGetValue("code", out var code) || code.Length is < 1 or > 8192 ||
                !fields.TryGetValue("state", out var state) || state.Length is < 1 or > 256)
                throw new InvalidDataException("OIDC authorization response refused.");
            using var callback = await PortalPost(connection, "/guidance/auth/callback", new FormUrlEncodedContent(fields), null, ct);
            authorization = Next(callback, grant == 0 ? "/connect/authorize" : "/guidance/");
        }
    }

    private async Task<IResult> Forward(HttpContext http, string route, SimpleSessions sessions, AuthorityData data)
    {
        if (!BrowserRequest(http)) return Deny(403);
        var confirm = HttpMethods.IsPost(http.Request.Method) && route is "confirmation" or "confirmation/receipt";
        if (confirm && http.Request.QueryString.HasValue) return Deny(400);
        var path = confirm ? WorkloadPath + route : DirectorBridgeRoute.UpstreamPath(http.Request.Method, route);
        if (path is null) return Deny(404);
        var actor = await sessions.ValidateBridgeSource(ResourceIdentity.Bearer(http.Request), data);
        if (actor is null || !connections.TryGetValue(actor.LegacySession, out var connection) ||
            connection.Account != actor.Account || connection.Expires <= DateTimeOffset.UtcNow)
            return Deny(401);

        var headers = http.Request.Headers;
        if (headers["X-CL-Guidance-Epoch"].Count != 1 ||
            headers["X-CL-Guidance-Epoch"][0] != connection.Epoch)
            return Deny(401);
        var read = HttpMethods.IsGet(http.Request.Method);
        if (!read && (headers["X-CSRF-Token"].Count != 1 || headers["X-CSRF-Token"][0] != connection.Csrf))
            return Deny(403);

        try
        {
            using var request = new HttpRequestMessage(new HttpMethod(http.Request.Method), path + http.Request.QueryString);
            request.Headers.Add("X-CL-Guidance-Epoch", connection.Epoch);
            if (!read)
            {
                if (!http.Request.HasJsonContentType()) return Deny(400);
                using var json = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted);
                if (route=="confirmation/receipt")
                {
                    var body=json.RootElement;
                    if (body.ValueKind!=JsonValueKind.Object || body.EnumerateObject().Count()!=3 ||
                        !body.TryGetProperty("confirmed",out var confirmed) || confirmed.ValueKind!=JsonValueKind.True ||
                        !body.TryGetProperty("challenge",out var challenge) || challenge.ValueKind!=JsonValueKind.String ||
                        challenge.GetString() is not {Length:43} key ||
                        !body.TryGetProperty("password",out var password) || password.ValueKind!=JsonValueKind.String ||
                        password.GetString() is not {Length:>0 and <=256} supplied) return Deny(403);
                    await using var tx=await data.Begin();
                    var live=await data.GetSession(actor.LegacySession);
                    var account=live is null ? null : await data.GetAccount(live.Alias);
                    var valid=live!=null && live.AccountId==actor.Account && live.EmployeeId==actor.Employee &&
                        account is {State:"ACTIVE"} && account.AccountId==actor.Account &&
                        http.RequestServices.GetRequiredService<Passwords>().Verify(account.PasswordHash,supplied)
                            != Microsoft.AspNetCore.Identity.PasswordVerificationResult.Failed;
                    await data.Audit(valid ? "director_password_verified" : "director_password_refused",
                        Guid.NewGuid(),actor.Account,actor.LegacySession);
                    await tx.CommitAsync();
                    if (!valid) return Deny(403);
                    // Only this authenticated workload can attest re-entry. Never forward the password.
                    request.Content=JsonContent.Create(new {challenge=key,passwordVerified=true,actor.LegacySession});
                }
                else request.Content = JsonContent.Create(json.RootElement.Clone());
                if (confirm) request.Headers.Add(WorkloadHeader, workload);
                else request.Headers.Add("Origin", PortalOrigin);
                request.Headers.Add("X-CSRF-Token", connection.Csrf);
            }
            using var response = await connection.Client.SendAsync(request, http.RequestAborted);
            return await Copy(response, http.RequestAborted);
        }
        catch (JsonException) { return Deny(400); }
        catch (HttpRequestException) { return Deny(503); }
    }

    internal async Task Revoke(Guid legacySession)
    {
        if (!connections.ContainsKey(legacySession)) return;
        await gate.WaitAsync();
        try
        {
            if (connections.TryRemove(legacySession, out var connection))
                await Close(connection, CancellationToken.None);
        }
        finally { gate.Release(); }
    }

    private static async Task<IResult> ReadBootstrap(Connection connection, DirectorBridgeIdentity actor, CancellationToken ct)
    {
        using var response = await connection.Client.GetAsync("/guidance/auth/bootstrap", ct);
        if (!response.IsSuccessStatusCode) return await Copy(response, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        using var parsed = JsonDocument.Parse(body);
        var root = parsed.RootElement;
        if (root.GetProperty("guidance").GetProperty("mode").GetString() != "director" ||
            root.GetProperty("user").GetProperty("idNumber").GetString() != actor.Employee)
            return Deny(403);
        var session = root.GetProperty("session");
        connection.Account = actor.Account;
        connection.Expires = session.GetProperty("absoluteExpiresAtUtc").GetDateTimeOffset();
        connection.Epoch = session.GetProperty("epoch").GetString() ?? throw new InvalidDataException();
        connection.Csrf = root.GetProperty("csrfToken").GetString() ?? throw new InvalidDataException();
        return Results.Content(body, "application/json");
    }

    private Connection CreateConnection()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = true, CookieContainer = new CookieContainer(),
            ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                certificate is not null && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None &&
                DateTime.UtcNow >= certificate.NotBefore.ToUniversalTime() && DateTime.UtcNow < certificate.NotAfter.ToUniversalTime() &&
                CryptographicOperations.FixedTimeEquals(pin, certificate.GetCertHash(HashAlgorithmName.SHA256))
        };
        return new(new HttpClient(handler) { BaseAddress = Portal, Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = 2 * 1024 * 1024 });
    }

    private async Task<HttpResponseMessage> Workload(Connection connection, string operation, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, WorkloadPath + operation);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Add(WorkloadHeader, workload);
        return await connection.Client.SendAsync(request, ct);
    }

    private static async Task<HttpResponseMessage> PortalPost(Connection connection, string path,
        HttpContent? body, string? csrf, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = body };
        request.Headers.Add("Origin", PortalOrigin);
        if (csrf is not null) request.Headers.Add("X-CSRF-Token", csrf);
        return await connection.Client.SendAsync(request, ct);
    }

    private async Task Close(Connection connection, CancellationToken ct)
    {
        try
        {
            if (connection.Csrf is not null)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/guidance/auth/logout");
                request.Headers.Add("Origin", PortalOrigin);
                request.Headers.Add("X-CSRF-Token", connection.Csrf);
                request.Headers.Add("X-CL-Guidance-Epoch", connection.Epoch);
                using var response = await connection.Client.SendAsync(request, ct);
                if (response.StatusCode == HttpStatusCode.NoContent) return;
            }
            using var revoked = await Workload(connection, "revoke", null, ct);
            if (!revoked.IsSuccessStatusCode)
                Console.Error.WriteLine("Director bridge upstream revocation was not confirmed.");
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) { }
        finally { connection.Client.Dispose(); }
    }

    private static Uri Next(HttpResponseMessage response, string path)
    {
        Require(response, HttpStatusCode.SeeOther);
        if (response.Headers.Location is not { } location ||
            !Uri.TryCreate(Portal, location, out var resolved) ||
            resolved.GetLeftPart(UriPartial.Authority) != PortalOrigin || resolved.AbsolutePath != path ||
            resolved.UserInfo.Length != 0 || resolved.Fragment.Length != 0)
            throw new InvalidDataException("Protected redirect refused.");
        return resolved;
    }

    private static void Require(HttpResponseMessage response, HttpStatusCode status)
    {
        if (response.StatusCode == status) return;
        var received = (int)response.StatusCode;
        throw new BridgeRefused(received is 401 or 403 or 429 ? received : 503);
    }

    private static async Task<IResult> Copy(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.NoContent) return Results.NoContent();
        var status = (int)response.StatusCode;
        if (response.Content.Headers.ContentType?.MediaType != "application/json") return Deny(status);
        return Results.Content(await response.Content.ReadAsStringAsync(ct), "application/json", statusCode: status);
    }

    private static IResult Deny(int status) =>
        Results.Json(new { code = status == 503 ? "authorization_unavailable" : "request_refused" }, statusCode: status);

    [GeneratedRegex("""<input\b[^>]*\bname="(?<name>code|state|iss)"[^>]*\bvalue="(?<value>[^"]+)"[^>]*>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex AuthorizationField();

    private sealed record Challenge([property:System.Text.Json.Serialization.JsonPropertyName("challenge")] Guid Value);
    private sealed class BridgeRefused(int status) : Exception { internal int Status { get; } = status; }
    private sealed class Connection(HttpClient client)
    {
        internal HttpClient Client { get; } = client;
        internal Guid Account { get; set; }
        internal DateTimeOffset Expires { get; set; }
        internal string? Epoch { get; set; }
        internal string? Csrf { get; set; }
    }
}
