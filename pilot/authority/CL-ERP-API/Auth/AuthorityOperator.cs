using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using OpenIddict.Abstractions;
using CounselLink.Erp.Portal;
using CounselLink.Erp.Data;
using static CounselLink.Erp.Auth.AuthorityHost;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace CounselLink.Erp.Auth;

internal static class AuthorityOperator
{
    internal static async Task Run(IServiceProvider services)
    {
        var data = services.GetRequiredService<AuthorityData>();
        var settings = services.GetRequiredService<AuthoritySettings>();
        var operation = await Console.In.ReadLineAsync();
        if (operation is "director-pilot-issue" or "director-pilot-revoke" or "director-pilot-expire")
        {
            await DirectorPilotOperator.Run(operation,data,services.GetRequiredService<IConfiguration>(),
                services.GetRequiredService<SyntheticFixture>());
            return;
        }
        var passwords = services.GetRequiredService<Passwords>();
        var syntheticOperation = passwords.UsesSyntheticPasswords &&
            operation is "prepare" or "sync-synthetic-passwords" or "verify-synthetic-passwords";
        if (syntheticOperation)
            await services.GetRequiredService<ErpDatabase>().VerifyFixtureAsync(CancellationToken.None);
        await using var tx = await data.Begin();
        string? response = null;
        switch (operation)
        {
            case "prepare" when syntheticOperation:
            case "sync-synthetic-passwords" when syntheticOperation:
            case "verify-synthetic-passwords" when syntheticOperation:
                if (operation == "prepare") await SyntheticCredentials.Prepare(data);
                response = await SyntheticCredentials.Synchronize(data, passwords, operation == "verify-synthetic-passwords");
                break;
            case "prepare":
                await Prepare(services, data, settings);
                await data.Audit("accounts_prepared", Guid.NewGuid());
                break;
            case "activate":
            case "recover":
            case "disable":
            case "passkey-supervise":
            case "passkey-withdraw":
                var alias = Alias(await Console.In.ReadLineAsync() ?? "");
                var account = alias is null ? null : await data.GetAccount(alias);
                if (account is null) throw new InvalidOperationException("Operator target refused.");
                if (operation is "passkey-supervise" or "passkey-withdraw")
                {
                    if (account.EmployeeId is null || account.State!="ACTIVE")
                        throw new InvalidOperationException("Passkey employee account required.");
                    if (operation=="passkey-supervise")
                        await SupervisePasskey(data,account);
                    else
                        await WithdrawPasskeys(data,account);
                    break;
                }
                if (operation == "disable")
                {
                    await data.Execute("""
                        UPDATE auth.Account SET State='DISABLED',Generation=Generation+1 WHERE AccountId=@AccountId;
                        UPDATE auth.CredentialAction SET EndedUtc=SYSUTCDATETIME() WHERE AccountId=@AccountId AND EndedUtc IS NULL;
                        """, account);
                    await RevokeAccount(data, account.AccountId);
                    await data.Audit("account_disabled", Guid.NewGuid(), account.AccountId);
                    break;
                }
                if (!Console.IsOutputRedirected)
                    throw new InvalidOperationException("A protected proof delivery pipe is required.");
                if (operation == "activate" ? account.State != "PENDING" : account.State != "ACTIVE")
                    throw new InvalidOperationException("Credential action state refused.");
                response = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
                await data.Execute("""
                    UPDATE auth.CredentialAction SET EndedUtc=SYSUTCDATETIME() WHERE AccountId=@AccountId AND EndedUtc IS NULL;
                    INSERT auth.CredentialAction(ActionId,AccountId,Purpose,Digest,ExpiresUtc)
                    VALUES(NEWID(),@AccountId,@purpose,@digest,DATEADD(minute,15,SYSUTCDATETIME()));
                    """, new { account.AccountId, purpose = operation == "activate" ? "ACTIVATE" : "RECOVER",
                    digest = SHA256.HashData(Encoding.ASCII.GetBytes(response)) });
                await data.Audit("credential_action_issued", Guid.NewGuid(), account.AccountId);
                break;
            default: throw new InvalidOperationException("Operator command refused.");
        }
        await tx.CommitAsync();
        if (response is not null) Console.Out.WriteLine(response);
    }

    private static async Task SupervisePasskey(AuthorityData data, Account account)
    {
        if (!Guid.TryParseExact(await Console.In.ReadLineAsync(), "D", out var sessionId) ||
            await data.GetSession(sessionId) is not { } session || session.AccountId!=account.AccountId)
            throw new InvalidOperationException("Verified live employee session required.");
        await data.Execute("""
            UPDATE e SET ClosedUtc=SYSUTCDATETIME() FROM auth.PasskeyEnrollment e JOIN auth.Session s ON s.SessionId=e.SessionId
                WHERE s.AccountId=@AccountId AND e.ClosedUtc IS NULL;
            IF EXISTS(SELECT 1 FROM auth.PasskeyEnrollment WHERE SessionId=@SessionId)
                THROW 56092,'A fresh supervised session is required.',1;
            INSERT auth.PasskeyEnrollment(SessionId,ExpiresUtc) VALUES(@SessionId,DATEADD(minute,10,SYSUTCDATETIME()));
            """, session);
        await data.Audit("passkey_enrollment_supervised",Guid.NewGuid(),session.AccountId,session.SessionId);
    }

    private static async Task WithdrawPasskeys(AuthorityData data, Account account)
    {
        await data.Execute("""
            DECLARE @now datetime2(3)=SYSUTCDATETIME();
            UPDATE auth.Passkey SET WithdrawnUtc=@now WHERE AccountId=@AccountId AND WithdrawnUtc IS NULL;
            UPDATE e SET ClosedUtc=@now FROM auth.PasskeyEnrollment e JOIN auth.Session s ON s.SessionId=e.SessionId
                WHERE s.AccountId=@AccountId AND e.ClosedUtc IS NULL;
            UPDATE auth.Account SET Generation=Generation+1 WHERE AccountId=@AccountId;
            """, account);
        await RevokeAccount(data,account.AccountId);
        await data.Audit("passkeys_withdrawn",Guid.NewGuid(),account.AccountId);
    }

    private static async Task Prepare(IServiceProvider services, AuthorityData data, AuthoritySettings settings)
    {
        await data.Execute("""
            IF NOT EXISTS(SELECT 1 FROM auth.Account)
            BEGIN
                INSERT auth.Account(AccountId,Alias,StudentId,EmployeeId)
                SELECT a.AccountID,COALESCE(s.IDNumber,e.EmployeeID),s.IDNumber,e.EmployeeID
                FROM [identity].UserAccount a
                LEFT JOIN directory.Student s ON a.PersonID=s.PersonID
                LEFT JOIN directory.Employee e ON a.PersonID=e.PersonID
                WHERE a.AccountStatus='UNPROVISIONED'
                  AND (s.IDNumber BETWEEN 'SYN0001' AND 'SYN0025' OR e.EmployeeID BETWEEN 'EMP0301' AND 'EMP0307');
            END;
            IF (SELECT COUNT(*) FROM auth.Account WHERE StudentId IS NOT NULL)<>25 OR
               (SELECT COUNT(*) FROM auth.Account WHERE EmployeeId IS NOT NULL)<>7
                THROW 56092,'Unexpected prepared fixture accounts.',1;
            """);
        if (services.GetService<SimpleSessions>() is not null) return;
        var manager = services.GetRequiredService<IOpenIddictApplicationManager>();
        var portal=services.GetRequiredService<IConfiguration>()["Portal:Enabled"]=="true";
        foreach (var clientId in new[] { ErpClient,CounselingClient,ErpAudience,CounselingAudience })
        {
            var audience = Audience(clientId);
            var secret = settings.Required("ClientSecret_" + clientId);
            if (secret.Length < 32) throw new InvalidOperationException("A strong workload client secret is required.");
            if (await manager.FindByClientIdAsync(clientId) is { } existing)
            {
                if (!await manager.ValidateClientSecretAsync(existing, secret))
                    throw new InvalidOperationException("Registration differs from protected configuration.");
                if (portal && audience is not null)
                {
                    var callback=new Uri(settings.Issuer,PortalUpstreams.CallbackPath);
                    var allowed=await manager.GetRedirectUrisAsync(existing);
                    if (allowed.Any(uri=>uri!=callback.AbsoluteUri && uri!=new Uri(settings.Issuer,"fixture/callback").AbsoluteUri))
                        throw new InvalidOperationException("Unexpected adapter callback registration.");
                    if (!allowed.Contains(callback.AbsoluteUri))
                    {
                        var update=new OpenIddictApplicationDescriptor();
                        await manager.PopulateAsync(update,existing);
                        update.RedirectUris.Add(callback);
                        await manager.UpdateAsync(existing,update);
                    }
                }
                continue;
            }
            var registration = new OpenIddictApplicationDescriptor
            {
                ClientId = clientId, ClientSecret = secret, ClientType = ClientTypes.Confidential
            };
            if (audience is null)
                registration.Permissions.Add(Permissions.Endpoints.Introspection);
            else
            {
                registration.RedirectUris.Add(new Uri(settings.Issuer,"fixture/callback"));
                if (portal) registration.RedirectUris.Add(new Uri(settings.Issuer,PortalUpstreams.CallbackPath));
                registration.Permissions.UnionWith([
                    Permissions.Endpoints.Authorization, Permissions.Endpoints.Token,
                    Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken,
                    Permissions.ResponseTypes.Code, Permissions.Prefixes.Scope + audience
                ]);
                registration.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
            }
            await manager.CreateAsync(registration);
        }
    }

    internal static Task<int> RevokeAccount(AuthorityData data, Guid account) => data.Execute("EXEC auth.RevokeAuthorityAccountSessions @account=@account;", new { account });
}
