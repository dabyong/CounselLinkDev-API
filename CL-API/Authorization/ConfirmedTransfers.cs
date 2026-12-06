using System.Globalization;
using CounselLink.API.Data;
using CounselLink.Hosting;
using Dapper;

namespace CounselLink.API.Authorization;

internal sealed record DirectTransferRow(Guid TransferId,Guid RequestId,int AppointmentId,string PreviousOwner,
    string NewOwner,DateTime AppointmentDate,TimeSpan StartTime,TimeSpan EndTime,string Version,DateTime OccurredUtc,string ReasonCode)
{
    internal DirectTransferReceipt Receipt() => new(RequestId,AppointmentId,TransferId,"Committed",PreviousOwner,NewOwner,
        AppointmentDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture), StartTime.ToString(@"hh\:mm\:ss"),
        EndTime.ToString(@"hh\:mm\:ss"),"Confirmed",Version,DateTime.SpecifyKind(OccurredUtc,DateTimeKind.Utc));
}

internal sealed record DirectTransferReceipt(Guid RequestId,int AffectedId,Guid TransferId,string Outcome,string PreviousOwner,
    string NewOwner,string AppointmentDate,string StartTime,string EndTime,string AppointmentStatus,string Version,DateTime OccurredUtc);
internal sealed record DirectTransferNotice(long NoticeId,Guid TransferId,int AppointmentId,DateTime AppointmentDate,
    TimeSpan StartTime,TimeSpan EndTime,string NewOwner,string NewCounselorName,DateTime OccurredUtc);
internal sealed record TransferDestination(string EmployeeId,string DisplayName);

internal sealed class ConfirmedTransfers(IDbConnectionFactory connections)
{
    internal const string Capability="director_confirmed_appointment_transfer";
    internal const string DirectFlag="PhaseRev11:DirectorTransfersEnabled";

    internal static bool Enabled(IConfiguration configuration) => RestrictedRuntime.Enabled(configuration) &&
        configuration[DirectFlag]=="true" && configuration["Phase72B:ManagementEnabled"]=="true" &&
        configuration["Phase73A:OperationsEnabled"]=="true" && configuration["PhaseR4A:AppointmentListsEnabled"]=="true";

    internal static void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/confirmed-transfers/v2/notifications",(HttpContext http,long? after,ConfirmedTransfers service)=>
            service.Inbox(http,after)).WithMetadata(new CounselingAccessAttribute(CounselingPolicy.StudentOrCounselor));

    private async Task<IResult> Inbox(HttpContext http,long? after)
    {
        http.Response.Headers.CacheControl="no-store";
        if (after<0 || http.Request.Query.Count>(after.HasValue ? 1 : 0) ||
            http.Request.Query.TryGetValue("after",out var cursors) && cursors.Count!=1) return Results.BadRequest();
        var actor=PolicyGate.Get(http).Actor;
        using var conn=connections.CreateConnection();
        var rows=(await conn.QueryAsync<DirectTransferNotice>(new CommandDefinition(
            "EXEC clauth.ReadDirectConfirmedTransferNotices @Actor,@Recipient,@Audience,@After;",
            new { Actor=actor.Account,Recipient=actor.Id,Audience=actor.Student ? "student" : "counselor",After=after??0 },
            cancellationToken:http.RequestAborted))).ToArray();
        return Results.Ok(new { items=rows.Select(row=>new
        {
            row.NoticeId,row.TransferId,row.AppointmentId,@event="Committed",
            appointmentDate=row.AppointmentDate.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
            startTime=row.StartTime.ToString(@"hh\:mm\:ss"),endTime=row.EndTime.ToString(@"hh\:mm\:ss"),
            row.NewOwner,row.NewCounselorName,occurredUtc=DateTime.SpecifyKind(row.OccurredUtc,DateTimeKind.Utc)
        }),next=rows.Length==100 ? rows[^1].NoticeId : (long?)null });
    }

    internal static ManagementFailure? TransferError(int number) => number switch
    {
        56542 => new(400,"invalid_transfer_request"),
        56543 or 56539 or 56531 or 56420 or 1205 or 1222 or -2 => new(503,"authorization_unavailable"),
        56544 => new(409,"appointment_ineligible"),
        56547 => new(409,"transfer_version_conflict"),
        >=51909 and <=51919 or 52021 => new(409,"schedule_conflict"),
        _ => null
    };
}
