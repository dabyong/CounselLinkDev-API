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
        // Keep the existing loopback readiness route. Confirmation happens in the ERP.
        group.MapGet("", () => Results.Text("Director confirmation is available in the ERP."));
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

    private sealed record Approval(DirectorCommandSelection Command,DateTimeOffset Expires);
    private static readonly ConcurrentDictionary<Guid,Approval> approvals=new();

    internal static bool Supports(string? operation) => operation is "onboard_counselor" or
        "move_counselor_department" or "remove_counselor_assignment" or "execute_confirmed_transfer";

    internal static bool Consume(Guid account,Guid session,string operation,string target,string digest)
    {
        return Supports(operation) && approvals.TryGetValue(session,out var proof) &&
            proof.Expires>DateTimeOffset.UtcNow && proof.Command.Account==account &&
            proof.Command.Operation==operation && Guid.TryParseExact(target,"D",out var id) &&
            proof.Command.Target==id && string.Equals(proof.Command.Digest,digest,StringComparison.OrdinalIgnoreCase) &&
            approvals.TryRemove(new(session,proof));
    }

    internal async Task<IResult> Commit(HttpContext http,string key,DirectorBridgeIdentity source,
        Guid session,PortalUpstreams upstream)
    {
        if (!pending.TryGetValue(key,out var entry) || entry.Expires<=DateTimeOffset.UtcNow ||
            http.Request.Headers["X-CL-Guidance-Epoch"].ToString()!=entry.Epoch ||
            http.Request.Headers["X-CSRF-Token"].ToString()!=entry.Csrf ||
            challenges.Claim(key,source.Account,source.LegacySession,session)!=entry.Selection ||
            !pending.TryRemove(new(key,entry)) || !Supports(entry.Selection.Operation))
            return Results.StatusCode(403);
        var approval=new Approval(entry.Selection,entry.Expires);
        if (!approvals.TryAdd(session,approval)) return Results.StatusCode(409);
        try
        {
            using var result=await Relay(upstream,entry,
                "/guidance/api/counseling/api/director/v1/commands/"+entry.Selection.Preview.ToString("D"),
                null,http.RequestAborted);
            return await Copy(result,http.RequestAborted);
        }
        finally { approvals.TryRemove(new(session,approval)); }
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
    }
}
