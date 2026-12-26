using System.Security.Cryptography;
using System.Text.Json;
using CounselLink.Erp.Resource;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

namespace CounselLink.Erp.Auth;

internal sealed record PasskeyAccount(Guid Id);

// The Framework handler uses Identity's store interfaces. Issuance, password handling
// and all session and account state remain with the existing authority.
internal sealed class AuthorityPasskeyStore(AuthorityData data) : IUserStore<PasskeyAccount>, IUserPasskeyStore<PasskeyAccount>
{
    public Task<string> GetUserIdAsync(PasskeyAccount user, CancellationToken ct) => Task.FromResult(user.Id.ToString("D"));

    public Task<PasskeyAccount?> FindByIdAsync(string id, CancellationToken ct) => Guid.TryParseExact(id, "D", out var account)
        ? data.One<PasskeyAccount>("SELECT AccountId AS Id FROM auth.Account WHERE AccountId=@account AND State='ACTIVE'", new { account })
        : Task.FromResult<PasskeyAccount?>(null);

    public Task<PasskeyAccount?> FindByPasskeyIdAsync(byte[] id, CancellationToken ct) =>
        data.One<PasskeyAccount>("""
            SELECT p.AccountId AS Id FROM auth.Passkey p JOIN auth.Account a ON a.AccountId=p.AccountId
            WHERE p.CredentialHash=@hash AND p.CredentialId=@id AND p.WithdrawnUtc IS NULL AND a.State='ACTIVE'
            """, new { id, hash=SHA256.HashData(id) });

    public async Task<UserPasskeyInfo?> FindPasskeyAsync(PasskeyAccount user, byte[] id, CancellationToken ct)
    {
        var credential = await data.One<string>("""
            SELECT CredentialData FROM auth.Passkey WHERE AccountId=@userId AND CredentialHash=@hash
              AND CredentialId=@id AND WithdrawnUtc IS NULL
            """, new { userId=user.Id, id, hash=SHA256.HashData(id) });
        return credential is null ? null : JsonSerializer.Deserialize<UserPasskeyInfo>(credential);
    }

    public async Task<IList<UserPasskeyInfo>> GetPasskeysAsync(PasskeyAccount user, CancellationToken ct)
    {
        var records = await data.Many<string>("""
            SELECT CredentialData FROM auth.Passkey WHERE AccountId=@Id AND WithdrawnUtc IS NULL
            ORDER BY CredentialHash
            """, user);
        return records.Select(record => JsonSerializer.Deserialize<UserPasskeyInfo>(record) ??
            throw new InvalidOperationException("Stored credential is invalid.")).ToList();
    }

    public void Dispose() { }
    public Task AddOrUpdatePasskeyAsync(PasskeyAccount user, UserPasskeyInfo passkey, CancellationToken ct) => throw new NotSupportedException();
    public Task RemovePasskeyAsync(PasskeyAccount user, byte[] id, CancellationToken ct) => throw new NotSupportedException();
    public Task<IdentityResult> CreateAsync(PasskeyAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task<IdentityResult> UpdateAsync(PasskeyAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task<IdentityResult> DeleteAsync(PasskeyAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task<PasskeyAccount?> FindByNameAsync(string name, CancellationToken ct) => throw new NotSupportedException();
    public Task<string?> GetUserNameAsync(PasskeyAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task SetUserNameAsync(PasskeyAccount user, string? name, CancellationToken ct) => throw new NotSupportedException();
    public Task<string?> GetNormalizedUserNameAsync(PasskeyAccount user, CancellationToken ct) => throw new NotSupportedException();
    public Task SetNormalizedUserNameAsync(PasskeyAccount user, string? name, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class PrivilegedPasskeys(AuthorityData data, IPasskeyHandler<PasskeyAccount> handler,
    AuthorityPasskeyStore store, IDataProtectionProvider protection)
{
    internal const string Origin = "https://localhost:54914";
    internal const string RpId = "localhost";
    private const string EnrollOperation = "enroll_passkey";
    private static readonly byte[] EnrollDigest = SHA256.HashData("enroll_passkey:v1"u8);
    private readonly IDataProtector stateProtector = protection.CreateProtector("CounselLink.PrivilegedPasskeys.State.v1");
    internal sealed record Submission(Guid CeremonyId, string? CredentialJson);
    internal sealed record ConsumeRequest(string? ActorAccessToken, string? Operation, string? Target, string? CommandDigest);
    internal sealed record CommandBinding(string? Operation,string? Target,string? Digest)
    {
        internal bool Valid() => Operation is "appoint" or "activate" or "deactivate" or
            "assign" or "onboard_counselor" or "move_counselor_department" or "remove_counselor_assignment" or "amend" or "transfer" or "end_assignment" or "replace" or "amend_coverage" or "end_coverage" or
            "allocate_intake" or "transfer_requested" or "transfer_case" or "approve_handoff" or "accept_handoff" or "revoke_handoff" or
            "publish_schedule" or "withdraw_schedule" or "execute_confirmed_transfer"
            && Guid.TryParseExact(Target,"D",out var key) && key!=Guid.Empty
            && Digest is { Length:64 } && Digest.All(char.IsAsciiHexDigit);
    }
    private sealed record ClaimedCeremony(string ProtectedState,string Operation,string Target,byte[] CommandDigest);

    internal async Task<IResult> Options(HttpContext http, Session session, bool enroll,CommandBinding? command=null)
    {
        var user = new PasskeyAccount(session.AccountId);
        string? state;
        string options;
        if (enroll)
        {
            if (!await HasEnrollment(session)) return Results.StatusCode(403);
            var result = await handler.MakeCreationOptionsAsync(new()
            {
                Id=user.Id.ToString("D"), Name=session.Alias, DisplayName=session.Alias
            }, http);
            (state, options) = (result.AttestationState, result.CreationOptionsJson);
        }
        else
        {
            if (command is null || !command.Valid()) return Results.StatusCode(403);
            if ((await store.GetPasskeysAsync(user, http.RequestAborted)).Count == 0) return Results.StatusCode(403);
            var result = await handler.MakeRequestOptionsAsync(user, http);
            (state, options) = (result.AssertionState, result.RequestOptionsJson);
        }

        var ceremonyId = Guid.NewGuid();
        var operation = enroll ? EnrollOperation : command!.Operation!;
        var target = enroll ? session.AccountId.ToString("D") : command!.Target!;
        await data.Execute("EXEC auth.BeginPasskeyCeremony @SessionId=@SessionId,@ceremonyId=@ceremonyId,@operation=@operation,@target=@target,@digest=@digest,@state=@state;", new { session.SessionId, ceremonyId, operation, target,
                digest=enroll ? EnrollDigest : Convert.FromHexString(command!.Digest!),
                state=stateProtector.Protect(state ?? throw new InvalidOperationException("Framework ceremony state is missing.")) });
        using var json = JsonDocument.Parse(options);
        return Results.Json(new { ceremonyId, publicKey=json.RootElement.Clone() });
    }

    internal async Task<IResult> Verify(HttpContext http, Session session, Submission input, bool enroll)
    {
        if (input.CeremonyId==Guid.Empty || input.CredentialJson is not { Length: >0 and <=10000 }) return Results.BadRequest();
        var state = await data.One<ClaimedCeremony>("EXEC auth.ClaimPasskeyCeremony @CeremonyId=@CeremonyId,@AccountId=@AccountId,@SessionId=@SessionId,@enroll=@enroll,@operation=@operation,@target=@target,@digest=@digest;", new { input.CeremonyId, session.AccountId, session.SessionId, enroll, operation=EnrollOperation,
              target=session.AccountId.ToString("D"),digest=EnrollDigest });
        if (state is null) return Results.StatusCode(403);
        var unprotected = stateProtector.Unprotect(state.ProtectedState);
        var verified = enroll ? await Enroll(http, session, input.CredentialJson, unprotected)
            : await Assert(http, session, input, unprotected,state);
        await data.Audit(verified ? enroll ? "passkey_enrolled" : "step_up_issued" : "passkey_refused",
            Guid.NewGuid(), session.AccountId, session.SessionId);
        return verified ? Results.NoContent() : Results.StatusCode(403);
    }

    private Task<bool> HasEnrollment(Session session) => data.One<bool>("""
        SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM auth.PasskeyEnrollment WHERE SessionId=@SessionId
            AND ExpiresUtc>SYSUTCDATETIME() AND ClosedUtc IS NULL) THEN 1 ELSE 0 END)
        """, session);

    private async Task<bool> Enroll(HttpContext http, Session session, string credential, string state)
    {
        if (!await HasEnrollment(session)) return false;
        var result = await handler.PerformAttestationAsync(new()
        {
            HttpContext=http, AttestationState=state, CredentialJson=credential
        });
        if (!result.Succeeded || result.UserEntity.Id!=session.AccountId.ToString("D") ||
            result.Passkey.CredentialId is not { Length: >0 and <=1024 } id || !result.Passkey.IsUserVerified) return false;
        return await data.One<bool>("EXEC auth.EnrollAuthorityPasskey @AccountId=@AccountId,@SessionId=@SessionId,@id=@id,@hash=@hash,@credential=@credential;", new { session.AccountId, session.SessionId, id, hash=SHA256.HashData(id), credential=JsonSerializer.Serialize(result.Passkey) });
    }

    private async Task<bool> Assert(HttpContext http, Session session, Submission input, string state,ClaimedCeremony command)
    {
        var result = await handler.PerformAssertionAsync(new()
        {
            HttpContext=http, AssertionState=state, CredentialJson=input.CredentialJson!,
        });
        if (!result.Succeeded)
        {
            var message = result.Failure?.Message ?? "";
            var kind = new[] { "origin", "verification", "not found", "user handle", "challenge", "signature", "counter", "credential" }
                .FirstOrDefault(candidate => message.Contains(candidate,StringComparison.OrdinalIgnoreCase));
            Console.Error.WriteLine($"Passkey verification refused ({kind ?? "framework"}).");
            return false;
        }
        if (result.User.Id!=session.AccountId || !result.Passkey.IsUserVerified)
        {
            Console.Error.WriteLine("Passkey verification refused (account or user verification binding).");
            return false;
        }
        var hash = SHA256.HashData(result.Passkey.CredentialId);
        if (!await data.One<bool>("EXEC auth.UpdateVerifiedPasskey @AccountId=@AccountId,@hash=@hash,@credential=@credential;", new { session.AccountId, hash, credential=JsonSerializer.Serialize(result.Passkey) }))
        {
            Console.Error.WriteLine("Passkey verification refused (credential state).");
            return false;
        }
        await data.Execute("EXEC auth.IssuePasskeyProof @SessionId=@SessionId,@CeremonyId=@CeremonyId,@hash=@hash,@operation=@operation,@target=@target,@digest=@digest;", new { session.SessionId, input.CeremonyId, hash, command.Operation,command.Target,digest=command.CommandDigest });
        return true;
    }

    internal static async Task<IResult> Consume(ConsumeRequest input, AuthorityData data, ResourceIdentity identity, IConfiguration config)
    {
        var actor = await identity.Authenticate(input.ActorAccessToken, AuthorityHost.CounselingAudience);
        if (actor is null) return Results.Unauthorized();
        var clinical=input.Operation is "approve_handoff" or "accept_handoff" or "revoke_handoff";
        if (actor.Student || (clinical ? actor.Id is not ("EMP0303" or "EMP0304" or "EMP0305" or "EMP0306") : actor.Id!="EMP0307") ||
            !new CommandBinding(input.Operation,input.Target,input.CommandDigest).Valid())
            return Results.StatusCode(403);

        await using var tx = await data.Begin();
        var live = await data.GetLiveAccess(actor.TokenId, actor.Audience);
        if (live is null || live.AccountId!=actor.Subject || live.SessionId!=actor.SessionId || actor.ExpiresUtc<=DateTime.UtcNow)
            return Results.Unauthorized();
        if (config["DirectorIntegration:Enabled"]=="true" &&
            CounselLink.Erp.Hosting.RestrictedRuntime.DirectorRevision(config) &&
            CounselLink.Erp.Portal.DirectorConfirmationRelay.Supports(input.Operation))
        {
            var accepted=CounselLink.Erp.Portal.DirectorConfirmationRelay.Consume(actor.Subject,actor.SessionId,
                input.Operation!,input.Target!,input.CommandDigest!);
            await data.Audit(accepted ? "step_up_consumed" : "step_up_refused",Guid.NewGuid(),actor.Subject,actor.SessionId);
            await tx.CommitAsync();
            return accepted ? Results.NoContent() : Results.StatusCode(403);
        }
        var consumed = await data.One<Guid?>("EXEC auth.ConsumePasskeyProof @Subject=@Subject,@SessionId=@SessionId,@operation=@operation,@target=@target,@digest=@digest;", new { actor.Subject, actor.SessionId, input.Operation,input.Target,digest=Convert.FromHexString(input.CommandDigest!) });
        await data.Audit(consumed is null ? "step_up_refused" : "step_up_consumed", Guid.NewGuid(), actor.Subject, actor.SessionId);
        await tx.CommitAsync();
        return consumed is null ? Results.StatusCode(403) : Results.NoContent();
    }
}
