using Microsoft.AspNetCore.Identity;

namespace CounselLink.Erp.Auth;

internal static class SyntheticCredentials
{
    internal static Task<int> Prepare(AuthorityData data) => data.Execute("""
        INSERT auth.Account(AccountId, Alias, StudentId, EmployeeId)
        SELECT u.AccountId, COALESCE(s.IDNumber, e.EmployeeID), s.IDNumber, e.EmployeeID
        FROM [identity].UserAccount u
        LEFT JOIN directory.Student s ON s.PersonID=u.PersonID
        LEFT JOIN directory.Employee e ON e.PersonID=u.PersonID
        WHERE u.AccountStatus='UNPROVISIONED'
          AND NOT EXISTS (SELECT 1 FROM auth.Account a WHERE a.AccountId=u.AccountId)
          AND ((s.IDNumber IS NOT NULL AND e.EmployeeID IS NULL) OR
               (s.IDNumber IS NULL AND e.EmployeeID IS NOT NULL))
          AND EXISTS (SELECT 1 FROM [identity].AccountRole r WHERE r.AccountID=u.AccountID
              AND r.RoleCode=CASE WHEN s.IDNumber IS NOT NULL THEN 'STUDENT' ELSE 'EMPLOYEE' END);
        """);

    internal static async Task<string> Synchronize(AuthorityData data, Passwords passwords, bool verifyOnly)
    {
        if (!passwords.UsesSyntheticPasswords)
            throw new InvalidOperationException("The protected synthetic password policy is required.");

        var accounts = (await data.Many<Account>("""
            SELECT a.*, c.PasswordHash
            FROM auth.Account a
            JOIN [identity].UserAccount u ON u.AccountId=a.AccountId
            LEFT JOIN auth.Credential c ON c.AccountId=a.AccountId
            ORDER BY a.Alias;
            """)).ToArray();
        if (accounts.Length == 0 || accounts.Any(a => AuthorityHost.Alias(a.Alias) != a.Alias))
            throw new InvalidOperationException("The approved synthetic account inventory is invalid.");

        var changed = 0;
        foreach (var account in accounts)
        {
            if (account.PasswordHash is not null &&
                passwords.Verify(account.PasswordHash, account.Alias) == PasswordVerificationResult.Success)
                continue;
            if (verifyOnly)
                throw new InvalidOperationException("A synthetic password hash is missing, outdated, or does not match its alias.");

            await data.Execute("""
                UPDATE auth.Credential SET PasswordHash=@hash, ChangedUtc=SYSUTCDATETIME()
                WHERE AccountId=@AccountId;
                IF @@ROWCOUNT=0 INSERT auth.Credential(AccountId,PasswordHash,ChangedUtc)
                    VALUES(@AccountId,@hash,SYSUTCDATETIME());
                UPDATE auth.Account SET Generation=Generation+1 WHERE AccountId=@AccountId;
                UPDATE auth.CredentialAction SET EndedUtc=SYSUTCDATETIME()
                WHERE AccountId=@AccountId AND EndedUtc IS NULL;
                """, new { account.AccountId, hash = passwords.Hash(account.Alias) });
            await AuthorityOperator.RevokeAccount(data, account.AccountId);
            await data.Audit("synthetic_password_sync", Guid.NewGuid(), account.AccountId);
            changed++;
        }

        return $"Synthetic accounts checked: {accounts.Length}. Credentials changed: {changed}.";
    }
}
