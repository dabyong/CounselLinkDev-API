using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;

namespace CounselLink.Erp.Auth;

// Internal authority contract only. Never bind these records directly to HTTP input.
// A future privileged-session verifier supplies Actor and the one-use attestation.
internal sealed record PrivilegedActor(Guid AccountId, Guid SessionId, long Revision);
internal enum AdminAction { GRANT_ADMIN, END_ADMIN, HOLD, RELEASE, REVOKE_SESSIONS, RECOVERY_HOLD }
internal enum AdminReason { STAFF_CHANGE, SECURITY, RECOVERY, ACCESS_REVIEW }
internal enum AdminStep { APPROVE, REJECT, COMMIT }
internal sealed record AdminProposal(Guid RequestId, Guid Target, long TargetRevision,
    AdminAction Action, AdminReason Reason);
internal sealed record AdminResult(string Outcome, long? Revision, DateTime? CommittedUtc);

internal sealed class SuperadminFoundation
{
    private readonly string? binding;

    // No service registration, browser endpoints or proof issuance in SA-01.
    internal SuperadminFoundation(IConfiguration configuration)
    {
        if (configuration["SA01:Enabled"] != "true" || configuration["R4BRestricted:Enabled"] != "true"
            || configuration["DirectorPhase2:VerificationEnabled"] != "true"
            || configuration["HostedSynthetic:Profile"] != null) return;
        var supplied = configuration.GetConnectionString("R4BErp");
        if (string.IsNullOrWhiteSpace(supplied)) return;
        var sql = new SqlConnectionStringBuilder(supplied);
        if (!sql.IntegratedSecurity || sql.InitialCatalog is not ("CounselLink_SA00_Mutation" or "CounselLink_SA00_Concurrency")
            || !StringComparer.OrdinalIgnoreCase.Equals(sql.DataSource, $@"lpc:{Environment.MachineName}\SQLEXPRESS")
            || sql.UserID.Length != 0 || sql.Password.Length != 0 || sql.AttachDBFilename.Length != 0
            || sql.FailoverPartner.Length != 0 || sql.TrustServerCertificate) return;
        binding = new SqlConnectionStringBuilder {
            IntegratedSecurity = true, DataSource = sql.DataSource, InitialCatalog = sql.InitialCatalog,
            Pooling = false, Enlist = false, ConnectRetryCount = 0, ConnectTimeout = 5,
            Encrypt = SqlConnectionEncryptOption.Optional, ApplicationName = "CounselLink SA01 pilot"
        }.ConnectionString;
    }

    internal Task<AdminResult> Enter(PrivilegedActor actor, CancellationToken ct) =>
        Execute(actor, "ENTER", Guid.NewGuid(), null, null, ct);

    internal Task<AdminResult> Prepare(PrivilegedActor actor, AdminProposal proposal, CancellationToken ct) =>
        Execute(actor, "PREPARE", proposal.RequestId, proposal, null, ct);

    internal Task<AdminResult> Confirm(PrivilegedActor actor, Guid request, AdminStep step, Guid proof, CancellationToken ct) =>
        Enum.IsDefined(step) && proof != Guid.Empty
            ? Execute(actor, step.ToString(), request, null, proof, ct)
            : Task.FromResult(new AdminResult("denied", null, null));

    internal Task<AdminResult> Receipt(PrivilegedActor actor, Guid request, CancellationToken ct) =>
        Execute(actor, "RECEIPT", request, null, null, ct);

    private async Task<AdminResult> Execute(PrivilegedActor actor, string stage, Guid request,
        AdminProposal? proposal, Guid? proof, CancellationToken ct)
    {
        if (binding is null) return new("disabled", null, null);
        if (actor.AccountId == Guid.Empty || actor.SessionId == Guid.Empty || actor.Revision < 0
            || request == Guid.Empty || proposal is not null && (proposal.Target == Guid.Empty
            || proposal.TargetRevision < 0 || !Enum.IsDefined(proposal.Action) || !Enum.IsDefined(proposal.Reason)))
            return new("denied", null, null);
        await using var db = new SqlConnection(binding);
        await db.OpenAsync(ct);
        // No automatic write retries. Resolve uncertain commits by request ID.
        return await db.QuerySingleAsync<AdminResult>(new CommandDefinition("sa01.Command", new {
            Session = actor.SessionId, Actor = actor.AccountId, ActorRevision = actor.Revision,
            Stage = stage, Request = request, Target = proposal?.Target, TargetRevision = proposal?.TargetRevision,
            Action = proposal?.Action.ToString(), Reason = proposal?.Reason.ToString(), Proof = proof
        }, commandType: CommandType.StoredProcedure, commandTimeout: 20, cancellationToken: ct));
    }
}
