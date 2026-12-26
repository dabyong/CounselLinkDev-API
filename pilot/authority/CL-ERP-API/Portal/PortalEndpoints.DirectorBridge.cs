using CounselLink.DirectorIntegration;
using CounselLink.Erp.Auth;
using Microsoft.AspNetCore.Antiforgery;

namespace CounselLink.Erp.Portal;

internal static partial class PortalEndpoints
{
    internal static async Task<IResult> BridgePreview(HttpContext http, PortalStore store, AuthorityData data,
        PortalUpstreams upstream, IAntiforgery csrf, DirectorConfirmationRelay relay,
        DirectorBridgeIdentity source, Guid issuerSession, Guid preview)
    {
        var handle = await BrowserHandle(http);
        if (handle is null || !MatchEpoch(http, handle)) return Results.Unauthorized();
        if (preview == Guid.Empty || http.Request.Headers["X-CSRF-Token"].Count != 1)
            return Results.BadRequest();
        http.Request.Headers.Origin = upstream.Origin;
        if (!await CheckCsrf(http, csrf, upstream)) return Results.StatusCode(403);

        return await WithTicket(store, handle, async ticket =>
        {
            if (ticket is not { Student: false } || ticket.IssuerSession != issuerSession ||
                ticket.Account != source.Account || ticket.Alias != source.Employee || !await Live(ticket, data))
                return Results.Unauthorized();
            var grant = await Fresh(http, store, handle, ticket, upstream, false);
            if (grant is null) return await Close(http, store, handle, ticket, data, 401);
            var (command, conflict) = await upstream.DirectorPreview(grant.AccessToken, preview, true, http.RequestAborted);
            if (conflict is not null) return Results.Json(new { code = conflict }, statusCode: 409);
            if (command is null || !command.Valid() ||
                command.Operation is not ("onboard_counselor" or "move_counselor_department" or "remove_counselor_assignment" or
                    "execute_confirmed_transfer") || !Guid.TryParseExact(command.Target, "D", out var target))
                return Results.StatusCode(403);
            var selection = new DirectorCommandSelection(source.LegacySession, issuerSession, source.Account, preview,
                command.Operation, target, command.Digest!);
            return await relay.Begin(http, selection, http.Request.Headers["X-CSRF-Token"].ToString(),
                http.Request.Headers[EpochHeader].ToString());
        });
    }
}
