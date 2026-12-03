using System.Data;
using System.Data.Common;
using CounselLink.API.Data;
using Dapper;

namespace CounselLink.API.Authorization;

internal sealed record IntakeSubmission(Guid RequestId,DateOnly Date,TimeOnly Start,TimeOnly End);

internal sealed class AppointmentProvenance(IDbConnectionFactory connections,AuthorityClient authority)
{
    private sealed record IntakeResult(int AppointmentId,bool Conflict);

    internal async Task CaptureAssigned(int appointment,VerifiedRequest request,EnrollmentFact fact,string source,CancellationToken ct)
    {
        // The existing student booking action owns the ambient transaction.
        using var db=connections.CreateConnection();
        await db.ExecuteAsync(new CommandDefinition("clauth.RecordAssignedAppointmentScope",
            new { appointment,request.Actor.Account,Student=request.Actor.Id,fact.EnrollmentId,
                Year=new DateTime(fact.StartYear,8,1),Department=fact.DepartmentCode,Program=fact.ProgramCode,fact.Grade,source },
            commandType:CommandType.StoredProcedure,cancellationToken:ct));
    }

    internal async Task<IResult> OpenIntake(HttpContext http,IntakeSubmission input)
    {
        var request=PolicyGate.Get(http);
        if (!request.Actor.Student) return Results.StatusCode(403);
        if (input.RequestId==Guid.Empty || !ValidSlot(input) || http.Request.QueryString.HasValue) return Results.BadRequest();
        var ct=http.RequestAborted;
        var day=ManagementStore.Day(input.Date);
        var start=input.Start.ToTimeSpan();
        var end=input.End.ToTimeSpan();
        await using var db=(DbConnection)connections.CreateConnection();
        await db.OpenAsync(ct);
        if (await db.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM clauth.ScheduleOfficeAllows(@day,@start,@end);",
            new { day,start,end },cancellationToken:ct))!=1) return Results.BadRequest();
        var facts=await authority.Facts(request.Token,"student_enrollment",request.Actor.Id,ct);
        if (facts?.Facts is null) return Results.StatusCode(503);
        var year=CounselingScope.AcademicYear(facts.AsOf);
        var enrollment=facts.Facts.Where(f=>f.IdNumber==request.Actor.Id && f.StartYear==year && f.Status=="ENROLLED").ToArray();
        if (enrollment.Length!=1 || input.Date<facts.AsOf || CounselingScope.AcademicYear(input.Date)!=year)
            return Results.NotFound();
        var fact=enrollment[0];
        await using var tx=await db.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        await db.ExecuteAsync(new CommandDefinition("""
            SET ANSI_NULLS ON; SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON;
            SET CONCAT_NULL_YIELDS_NULL ON; SET QUOTED_IDENTIFIER ON; SET NUMERIC_ROUNDABORT OFF;
            """+ManagementStore.ScopeLockSql,new { Mode="Shared" },tx,10,cancellationToken:ct));
        var result=await db.QuerySingleAsync<IntakeResult>(new CommandDefinition("clauth.OpenStudentIntake",
            new
            {
                request.Actor.Account,Student=request.Actor.Id,fact.EnrollmentId,
                Year=new DateTime(year,8,1),Department=fact.DepartmentCode,Program=fact.ProgramCode,
                fact.Grade,input.RequestId,day,start,end
            },tx,10,CommandType.StoredProcedure,cancellationToken:ct));
        if (result.Conflict) return Results.Conflict(new { code="request_id_conflict" });
        await tx.CommitAsync(ct);
        return Results.Ok(new { appointmentId=result.AppointmentId,statusId=1 });
    }

    private static bool ValidSlot(IntakeSubmission slots) =>
        slots.Date!=default && slots.Start<slots.End &&
        slots.Start.Ticks%TimeSpan.TicksPerSecond==0 && slots.End.Ticks%TimeSpan.TicksPerSecond==0 &&
        slots.End-slots.Start<=TimeSpan.FromHours(2);
}
