using System.Data;
using CounselLink.Hosting;
using CounselLink.API.DTOs;
using Dapper;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Repositories;

public interface IRescheduleV2Repository
{
    Task<(int ProposalId, string Message)> ProposeAsync(int appointmentId, RescheduleV2ProposalDto request, DateTime start, DateTime end, CancellationToken ct);
    Task<string> DecideAsync(int appointmentId, RescheduleV2DecisionDto request, string decision, CancellationToken ct);
    Task<RescheduleV2PendingDto?> GetPendingAsync(int appointmentId, string role, string actorId, CancellationToken ct);
}

public sealed class RescheduleV2Repository : IRescheduleV2Repository
{
    private readonly string _connectionString;

    public RescheduleV2Repository(IConfiguration configuration)
    {
        _connectionString = HostedStage.Enabled(configuration)
            ? HostedStage.Connection(configuration, enlist: true)
            : configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("DefaultConnection is not configured.");
    }

    public async Task<(int ProposalId, string Message)> ProposeAsync(int appointmentId, RescheduleV2ProposalDto request, DateTime start, DateTime end, CancellationToken ct)
    {
        await using var connection = new SqlConnection(_connectionString);
        var p = ActorParameters(appointmentId, request.ActorRole, request.ActorID);
        p.Add("@NewStart", start, DbType.DateTime2);
        p.Add("@NewEnd", end, DbType.DateTime2);
        p.Add("@RescheduleNote", request.RescheduleNote.Trim(), DbType.String);
        p.Add("@ExpectedPendingProposalID", request.ExpectedPendingProposalId, DbType.Int32);
        p.Add("@NewProposalID", dbType: DbType.Int32, direction: ParameterDirection.Output);
        await connection.ExecuteAsync(new CommandDefinition("dbo.spCL_RescheduleProposeV2", p,
            commandType: CommandType.StoredProcedure, cancellationToken: ct));
        return (p.Get<int>("@NewProposalID"), p.Get<string>("@Message"));
    }

    public async Task<string> DecideAsync(int appointmentId, RescheduleV2DecisionDto request, string decision, CancellationToken ct)
    {
        await using var connection = new SqlConnection(_connectionString);
        var p = ActorParameters(appointmentId, request.ActorRole, request.ActorID);
        p.Add("@ProposalID", request.ProposalId, DbType.Int32);
        var procedure = "dbo.spCL_RescheduleAcceptV2";
        if (decision != "Accept")
        {
            procedure = "dbo.spCL_RescheduleDecideV2";
            p.Add("@Decision", decision, DbType.AnsiString, size: 9);
        }
        await connection.ExecuteAsync(new CommandDefinition(procedure, p,
            commandType: CommandType.StoredProcedure, cancellationToken: ct));
        return p.Get<string>("@Message");
    }

    private static DynamicParameters ActorParameters(int appointmentId, string role, string actorId)
    {
        var p = new DynamicParameters();
        p.Add("@AppointmentID", appointmentId, DbType.Int32);
        p.Add("@ActorRole", role, DbType.AnsiString, size: 10);
        p.Add("@ActorID", actorId, DbType.AnsiString, size: 7);
        p.Add("@Message", dbType: DbType.AnsiString, direction: ParameterDirection.Output, size: 255);
        return p;
    }

    public async Task<RescheduleV2PendingDto?> GetPendingAsync(int appointmentId, string role, string actorId, CancellationToken ct)
    {
        const string sql = @"
DECLARE @NowPh datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME());
SELECT h.RescheduleHistoryID, h.AppointmentID, h.Origin, h.ProposalStatus,
       h.OriginalStartDateTime, h.OriginalEndDateTime, h.ProposedStartDateTime, h.ProposedEndDateTime,
       h.RescheduleNote, h.ProposedAt
FROM dbo.fnCL_ActiveV2Reservations(@NowPh) v
JOIN dbo.AppointmentRescheduleHistory h ON h.RescheduleHistoryID = v.RescheduleHistoryID
WHERE v.AppointmentID = @AppointmentID
  AND ((@ActorRole = 'Student' AND h.ProposalStudentID = @ActorID)
    OR (@ActorRole = 'Counselor' AND h.ProposalCounselorID = @ActorID));";
        await using var connection = new SqlConnection(_connectionString);
        var p = new DynamicParameters();
        p.Add("@AppointmentID", appointmentId, DbType.Int32);
        p.Add("@ActorRole", role, DbType.AnsiString, size: 10);
        p.Add("@ActorID", actorId, DbType.AnsiString, size: 7);
        return await connection.QuerySingleOrDefaultAsync<RescheduleV2PendingDto>(
            new CommandDefinition(sql, p, cancellationToken: ct));
    }
}
