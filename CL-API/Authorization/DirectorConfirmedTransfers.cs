using Microsoft.Data.SqlClient;

namespace CounselLink.API.Authorization;

internal sealed partial class DirectorManagement
{
    private const string TransferConfirmed="execute_confirmed_transfer";
    private static readonly string[] TransferReasons=["COUNSELOR_UNAVAILABLE","WORKLOAD_BALANCING","STAFF_REASSIGNMENT",
        "COUNSELOR_DEPARTURE","COVERAGE_CHANGE","ADMINISTRATIVE_CORRECTION"];
    private static bool ConfirmedOperation(DirectorCommand command) => command.Operation==TransferConfirmed;

    private static bool ValidConfirmed(DirectorCommand command) => command.Id is >0 and <=int.MaxValue &&
        command.Program is null && command.Grade is null && command.To is null && command.TransferProposalId is null &&
        AuthorityClient.ValidId(command.EmployeeId) && AuthorityClient.ValidId(command.Destination) &&
        command.EmployeeId!=command.Destination && command.From!=default &&
        command.ExpectedVersion is { Length:64 } && command.ExpectedVersion.All(char.IsAsciiHexDigit) &&
        TransferReasons.Contains(command.Reason,StringComparer.Ordinal);

    private static void MapConfirmedTransfers(RouteGroupBuilder group)
    {
        group.MapGet("/confirmed-transfers",(HttpContext http,int year,string department,int appointmentId,DirectorManagement service)=>
            service.ReadConfirmedTransferWork(http,year,department,appointmentId,destinations:false));
        group.MapGet("/confirmed-transfer-destinations",(HttpContext http,int year,string department,int appointmentId,DirectorManagement service)=>
            service.ReadConfirmedTransferWork(http,year,department,appointmentId,destinations:true));
    }

    private async Task AuthorizeConfirmed(ManagementStore store,VerifiedRequest request,int year,string department,CancellationToken ct)
    {
        foreach (var capability in new[] { ConfirmedWorkRead,ConfirmedTransfers.Capability })
        {
            await store.Grants(request.Actor.Account,capability,year,[department]);
            if (await authority.DirectorFacts(request.Token,null,department,year,null,null,capability,ct) is null)
                throw new ManagementFailure(404,"resource_not_found");
        }
    }

    private static async Task<DirectTransferReceipt?> ChangeConfirmed(ManagementStore store,VerifiedRequest request,
        DirectorCommand command,bool apply)
    {
        var result=await store.One<DirectTransferRow>("""
            EXEC clauth.ExecuteConfirmedTransfer @Appointment,@Actor,@Request,@Source,@Destination,
                @Expected,@Year,@Department,@Day,@Reason,@Apply;
            """,new { Appointment=(int)command.Id!.Value,Actor=request.Actor.Account,Request=command.RequestId,
                Source=command.EmployeeId,command.Destination,Expected=command.ExpectedVersion!.ToUpperInvariant(),
                Year=ManagementStore.Day(new DateOnly(command.Year,8,1)),command.Department,Day=ManagementStore.Day(command.From),
                command.Reason,Apply=apply });
        if (!apply) return null;
        if (result is null || result.RequestId!=command.RequestId || result.AppointmentId!=command.Id)
            throw new ManagementFailure(503,"transfer_outcome_unavailable");
        return result.Receipt();
    }

    private Task<IResult> ReadConfirmedTransferWork(HttpContext http,int year,string department,int appointmentId,bool destinations)
    {
        http.Response.Headers.CacheControl="no-store";
        if (appointmentId<=0 || year is <2000 or >2197 || !ManagementStore.Departments.Contains(department) ||
            http.Request.Query.Count!=3 || http.Request.Query.Any(pair=>pair.Value.Count!=1))
            return Task.FromResult<IResult>(Results.BadRequest());
        return Within(http,destinations,async (store,request,ct) =>
        {
            await AuthorizeConfirmed(store,request,year,department,ct);
            if (!destinations)
            {
                var rows=await store.Many<DirectTransferRow>("""
                    EXEC clauth.ReadDirectConfirmedTransferHistory @Actor,@Appointment,@Year,@Department;
                    """,new { Actor=request.Actor.Account,Appointment=appointmentId,
                        Year=ManagementStore.Day(new DateOnly(year,8,1)),Department=department });
                return Results.Ok(new { items=rows.Take(100).Select(row=>new { receipt=row.Receipt(), row.ReasonCode }) });
            }

            var appointment=await store.Operational(appointmentId);
            if (appointment is not { Consistent:true,Type:1,Status:2,Attendance:1,Owner:not null } ||
                appointment.Department!=department || appointment.SchoolYear!=ManagementStore.Day(new DateOnly(year,8,1)))
                return Results.NotFound();
            var candidates=await store.Many<TransferDestination>("""
                SELECT DISTINCT c.EmployeeID,CONCAT(c.FirstName,' ',c.LastName) AS DisplayName
                FROM dbo.Counselor c JOIN clauth.EffectiveCounselorScope(@day) s ON s.EmployeeId=c.EmployeeID
                WHERE s.SchoolYear=@SchoolYear AND s.Department=@Department AND s.CanBook=1 AND c.EmployeeID<>@Owner
                  AND (s.Program IS NULL OR s.Program=@Program) AND (s.Grade IS NULL OR s.Grade=@Grade)
                ORDER BY c.EmployeeID;
                """,new { day=appointment.ServiceDate,appointment.SchoolYear,appointment.Department,appointment.Owner,
                    appointment.Program,appointment.Grade });
            var eligible=new List<TransferDestination>();
            foreach (var target in candidates)
            {
                var trial=new DirectorCommand(Guid.NewGuid(),TransferConfirmed,appointment.Owner,year,department,
                    DateOnly.FromDateTime(appointment.ServiceDate),null,"ADMINISTRATIVE_CORRECTION",Id:appointmentId,
                    ExpectedVersion:appointment.Version,Destination:target.EmployeeId);
                try
                {
                    await ChangeConfirmed(store,request,trial,apply:false);
                    eligible.Add(target);
                }
                catch (SqlException error) when (ConfirmedTransfers.TransferError(error.Number)?.Status==409)
                {
                    // Read-only trials leave no proposal, hold or lifecycle events.
                }
            }
            return Results.Ok(new { appointmentId,appointment.Version,items=eligible });
        },isolation:destinations ? System.Data.IsolationLevel.Serializable : System.Data.IsolationLevel.ReadCommitted);
    }
}
