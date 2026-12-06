using CounselLink.API.Data;
using CounselLink.Hosting;
using Dapper;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Authorization;

// REV-11: only committed direct transfers are exposed on the participant inbox.
// Receipt-011 proposals, decisions and notices remain archival SQL evidence.
internal sealed record DirectTransferView(Guid TransferId,int AppointmentId,Guid RequestId,string PreviousOwner,string NewOwner,
    string PreviousCounselorName,string NewCounselorName,DateTime AppointmentDate,TimeSpan StartTime,TimeSpan EndTime,
    string Outcome,string AppointmentStatus,string Version,string ReasonCode,DateTime OccurredUtc);
internal sealed record DirectTransferNotice(long NoticeId,Guid TransferId,int AppointmentId,string Event,
    DateTime AppointmentDate,TimeSpan StartTime,TimeSpan EndTime,string ProposedCounselor,string ProposedCounselorName,DateTime OccurredUtc);
internal sealed record TransferDestination(string EmployeeId,string DisplayName);

internal sealed class ConfirmedTransfers(IDbConnectionFactory connections)
{
    internal const string Capability="director_confirmed_appointment_transfer";
    internal const string DirectFlag="PhaseRev11:DirectorTransfersEnabled";
    internal static bool Enabled(IConfiguration configuration) => RestrictedRuntime.Enabled(configuration) &&
        configuration[DirectFlag]=="true" && configuration["Phase72B:ManagementEnabled"]=="true" &&
        configuration["Phase73A:OperationsEnabled"]=="true" && configuration["PhaseR4A:AppointmentListsEnabled"]=="true";

    internal static void Map(IEndpointRouteBuilder app)
    {
        var group=app.MapGroup("/api/confirmed-transfers/v2")
            .WithMetadata(new CounselingAccessAttribute(CounselingPolicy.StudentOrCounselor));
        group.MapGet("/notifications",(HttpContext http,long? after,ConfirmedTransfers service)=>service.Inbox(http,after));
    }

    private async Task<IResult> Inbox(HttpContext http,long? after)
    {
        http.Response.Headers.CacheControl="no-store";
        if (after<0 || http.Request.Query.Count>(after.HasValue ? 1 : 0) ||
            http.Request.Query.TryGetValue("after",out var cursors) && cursors.Count!=1) return Results.BadRequest();
        var actor=PolicyGate.Get(http).Actor;
        try
        {
            using var conn=connections.CreateConnection();
            var items=(await conn.QueryAsync<DirectTransferNotice>(new CommandDefinition(
                "EXEC clauth.ReadDirectConfirmedTransferNotices @Actor,@Audience,@Recipient,@After;",
                new { Actor=actor.Account,Audience=actor.Student ? "student" : "counselor",Recipient=actor.Id,After=after??0 },
                cancellationToken:http.RequestAborted))).Select(n=>n with { OccurredUtc=DateTime.SpecifyKind(n.OccurredUtc,DateTimeKind.Utc) }).ToArray();
            return Results.Ok(new { items,next=items.Length==100 ? items[^1].NoticeId : (long?)null });
        }
        catch (SqlException error) when (TransferError(error.Number) is { } outcome)
        {
            return Results.Json(new { code=outcome.Code },statusCode:outcome.Status);
        }
    }

    internal static ManagementFailure? TransferError(int number) => number switch
    {
        56542 => new(400,"invalid_transfer_request"),
        56543 or 56539 or 56530 or 56531 or 56420 or 1205 or 1222 or -2 => new(503,"authorization_unavailable"),
        56544 => new(409,"appointment_ineligible"),
        56547 => new(409,"transfer_version_conflict"),
        >=51909 and <=51919 or 52021 => new(409,"schedule_conflict"),
        _ => null
    };
}
