using CounselLink.DirectorIntegration;

namespace CounselLink.Erp.Auth;

internal static class ProtectedDirectorBridgeIdentity
{
    internal static async Task<Guid?> Resolve(DirectorBridgeIdentity established, AuthorityData data)
    {
        await using var tx = await data.Begin();
        var match = await data.One<MatchedAccount>("""
            SELECT a.AccountId
            FROM auth.Account a JOIN [identity].UserAccount u ON u.AccountID=a.AccountId
            WHERE a.AccountId=@Account AND a.EmployeeId=@Employee AND a.StudentId IS NULL
              AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED';
            """, new { established.Account, established.Employee });
        await tx.CommitAsync();
        return match?.AccountId;
    }

    private sealed record MatchedAccount(Guid AccountId);
}
