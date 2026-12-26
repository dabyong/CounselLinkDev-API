using System.Security.Cryptography;
using CounselLink.API.Authorization;
using CounselLink.DirectorIntegration;
using CounselLink.Erp.Auth;
using CounselLink.Erp.Data;

internal sealed class LegacyDirectorBridgeIssuer(SimpleSessions sessions, AuthorityData data,
    SimpleBridge authority, CounselingScope scope, SyntheticFixture fixture)
{
    internal Task<string?> Issue(string? bearer, Guid challenge, ECDsa signingKey,
        DirectorBridgeExchange exchange, CancellationToken cancellationToken)
    {
        if (bearer is null)
            return Task.FromResult<string?>(null);

        return exchange.Issue(challenge, signingKey, _ => sessions.ValidateBridgeSource(bearer, data),
            (identity, ct) => IsDirector(bearer, identity, ct), cancellationToken);
    }

    internal async Task<bool> CanOpen(string? bearer, CancellationToken ct)
    {
        if (await sessions.ValidateBridgeSource(bearer, data) is null)
            return false;

        var year = CounselingScope.AcademicYear(fixture.AsOf);
        foreach (var department in ManagementStore.Departments)
        {
            if (await authority.DirectorFactsForCalendar(bearer!, null, department, year, null, null,
                    "director_aggregate", ct, useBridgeCalendar: true) is not null)
                return true;
        }
        return false;
    }

    private async Task<bool> IsDirector(string bearer, DirectorBridgeIdentity identity, CancellationToken ct)
    {
        var year = CounselingScope.AcademicYear(fixture.AsOf);
        var granted = await scope.GrantedDepartments(identity.Account, "portal_director", year, ct);
        foreach (var department in ManagementStore.Departments.Intersect(granted, StringComparer.Ordinal))
        {
            // Use the established Director eligibility check for the current actor
            // and active Guidance service; it does not replace the live portal grant.
            if (await authority.DirectorFactsForCalendar(bearer, null, department, year, null, null,
                    "director_aggregate", ct, useBridgeCalendar: true) is not null)
                return true;
        }
        return false;
    }
}
