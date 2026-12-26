using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using CounselLink.DirectorIntegration;
using CounselLink.Erp.Auth;

namespace CounselLink.Erp.Portal;

internal sealed class DirectorConfirmationRelay
{
    private readonly DirectorCommandChallenges challenges = new(TimeProvider.System);
    private readonly ConcurrentDictionary<string, Pending> pending = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim register = new(1);
    private const string Channel = "/guidance/director/confirm";

    internal void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Channel).WithMetadata(new PortalRoute());
        group.MapGet("", Page);
        group.MapGet("/handoff.js", () => Results.Content(Script, "text/javascript"));
        group.MapPost("/options", Options).RequireRateLimiting("credentials");
        group.MapPost("/verify", Verify).RequireRateLimiting("credentials");
    }

    internal async Task<IResult> Begin(HttpContext http, DirectorCommandSelection selection, string csrf, string epoch)
    {
        var cookie = http.Request.Headers.Cookie.ToString();
        if (cookie.Length is < 1 or > 12000) return Results.StatusCode(403);

        await register.WaitAsync(http.RequestAborted);
        try
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var item in pending)
                if (item.Value.Expires <= now) pending.TryRemove(item);
            if (pending.Count >= 64) return Results.StatusCode(429);
            var key = challenges.Open(selection);
            if (key is null) return Results.StatusCode(403);
            var entry = new Pending(selection, cookie, csrf, epoch, now.AddMinutes(1));
            if (!pending.TryAdd(key, entry)) return Results.StatusCode(503);
            return Results.Ok(new { challenge = key });
        }
        finally { register.Release(); }
    }

    internal IResult Receipt(string challenge, Guid legacySession)
    {
        if (!pending.TryGetValue(challenge, out var entry) || entry.Expires <= DateTimeOffset.UtcNow ||
            entry.Selection.LegacySession != legacySession)
            return Results.NotFound();
        JsonElement? result;
        lock (entry) result = entry.Receipt;
        return result is null ? Results.StatusCode(409) : Results.Json(result.Value);
    }

    private static IResult Page(HttpContext http)
    {
        if (http.Request.QueryString.HasValue) return Results.NotFound();
        http.Response.Headers.ContentSecurityPolicy =
            "default-src 'none'; script-src 'self'; connect-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'";
        return Results.Content("""
            <!doctype html><html lang="en"><meta charset="utf-8">
            <title>Confirm Director command</title><main><h1>Confirm Director command</h1>
            <form id="confirmation"><label>ERP password <input id="password" type="password" autocomplete="current-password" required></label>
            <button type="submit">Confirm with passkey</button></form>
            <button id="cancel" type="button">Cancel</button><p id="status" role="status"></p></main>
            <script src="/guidance/director/confirm/handoff.js"></script></html>
            """, "text/html; charset=utf-8");
    }

    private async Task<IResult> Options(HttpContext http, OptionsInput input, PortalUpstreams upstream)
    {
        if (!Admit(http, input.Challenge, out var entry) || input.Password is not { Length: >0 and <=256 } ||
            challenges.Claim(input.Challenge, entry.Selection.Account, entry.Selection.LegacySession,
                entry.Selection.ProtectedSession) is null)
            return Results.StatusCode(403);
        using var result = await Relay(upstream, entry, "/guidance/auth/step-up/options",
            new { previewId = entry.Selection.Preview, input.Password }, http.RequestAborted);
        if (!result.IsSuccessStatusCode) return await Copy(result, http.RequestAborted);
        using var body = JsonDocument.Parse(await result.Content.ReadAsStringAsync(http.RequestAborted));
        var ceremony = body.RootElement.GetProperty("ceremonyId").GetGuid();
        lock (entry) entry.Ceremony = ceremony;
        return Results.Json(body.RootElement.Clone());
    }

    private async Task<IResult> Verify(HttpContext http, VerifyInput input, PortalUpstreams upstream)
    {
        if (!Admit(http, input.Challenge, out var entry) || input.CeremonyId == Guid.Empty ||
            input.CredentialJson is not { Length: >0 and <=10000 })
            return Results.StatusCode(403);
        lock (entry)
        {
            if (entry.Ceremony != input.CeremonyId) return Results.StatusCode(403);
            entry.Ceremony = Guid.Empty;
        }
        using var verified = await Relay(upstream, entry, "/guidance/auth/step-up/verify",
            new { input.CeremonyId, input.CredentialJson }, http.RequestAborted);
        if (!verified.IsSuccessStatusCode) return await Copy(verified, http.RequestAborted);
        if (entry.Expires <= DateTimeOffset.UtcNow) return Results.StatusCode(403);
        using var commit = await Relay(upstream, entry,
            "/guidance/api/counseling/api/director/v1/commands/" + entry.Selection.Preview.ToString("D"),
            null, http.RequestAborted);
        if (!commit.IsSuccessStatusCode) return await Copy(commit, http.RequestAborted);
        using var receipt = JsonDocument.Parse(await commit.Content.ReadAsStringAsync(http.RequestAborted));
        lock (entry) entry.Receipt = receipt.RootElement.Clone();
        return Results.NoContent();
    }

    private bool Admit(HttpContext http, string? challenge, out Pending entry)
    {
        entry = null!;
        var headers = http.Request.Headers;
        if (headers.Origin.Count != 1 || headers.Origin[0] != PrivilegedPasskeys.Origin ||
            headers["Sec-Fetch-Site"].Count != 1 || headers["Sec-Fetch-Site"][0] != "same-origin" ||
            !http.Request.HasJsonContentType() || http.Request.QueryString.HasValue || challenge is not { Length:43 } ||
            !pending.TryGetValue(challenge, out var current) || current.Expires <= DateTimeOffset.UtcNow)
            return false;
        entry = current;
        return true;
    }

    private static async Task<HttpResponseMessage> Relay(PortalUpstreams upstream, Pending entry, string path,
        object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Add("Origin", upstream.Origin);
        request.Headers.Add("X-CL-Guidance-Epoch", entry.Epoch);
        request.Headers.Add("X-CSRF-Token", entry.Csrf);
        request.Headers.TryAddWithoutValidation("Cookie", entry.Cookie);
        return await upstream.SendConfirmation(request, ct);
    }

    private static async Task<IResult> Copy(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        return response.Content.Headers.ContentType?.MediaType == "application/json"
            ? Results.Content(await response.Content.ReadAsStringAsync(ct), "application/json", statusCode: status)
            : Results.StatusCode(status);
    }

    private sealed class Pending(DirectorCommandSelection selection, string cookie, string csrf, string epoch,
        DateTimeOffset expires)
    {
        internal DirectorCommandSelection Selection { get; } = selection;
        internal string Cookie { get; } = cookie;
        internal string Csrf { get; } = csrf;
        internal string Epoch { get; } = epoch;
        internal DateTimeOffset Expires { get; } = expires;
        internal Guid Ceremony;
        internal JsonElement? Receipt;
    }

    private sealed record OptionsInput(string? Challenge, string? Password);
    private sealed record VerifyInput(string? Challenge, Guid CeremonyId, string? CredentialJson);
    private const string Script = """
        (() => {
          'use strict';
          const openerWindow = window.opener;
          const challenge = location.hash.slice(1);
          history.replaceState(null, '', location.pathname);
          const form = document.querySelector('#confirmation');
          const password = document.querySelector('#password');
          const status = document.querySelector('#status');
          const controller = new AbortController();
          document.querySelector('#cancel').onclick = () => { controller.abort(); window.close(); };
          const send = (route, body) => fetch('/guidance/director/confirm/' + route, {
            method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
            mode: 'same-origin', credentials: 'same-origin', redirect: 'error', cache: 'no-store',
            signal: controller.signal
          });
          form.onsubmit = async event => {
            event.preventDefault();
            if (!openerWindow || !/^[A-Za-z0-9_-]{43}$/.test(challenge)) return;
            form.querySelector('button').disabled = true;
            try {
              const start = send('options', { challenge, password: password.value });
              password.value = '';
              const options = await start;
              if (!options.ok) throw new Error();
              const data = await options.json();
              const publicKey = PublicKeyCredential.parseRequestOptionsFromJSON(data.publicKey);
              const credential = await navigator.credentials.get({ publicKey, signal: controller.signal });
              if (!credential) throw new Error();
              const result = await send('verify', { challenge, ceremonyId: data.ceremonyId,
                credentialJson: JSON.stringify(credential) });
              if (!result.ok) throw new Error();
              openerWindow.postMessage({ protocol: 'counsellink:director-confirmation:v1', challenge }, 'http://localhost:4900');
            } catch (_) { status.textContent = 'Confirmation could not be completed. Return to the ERP and try again.'; }
          };
        })();
        """;
}
