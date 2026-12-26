using CounselLink.Erp.Auth;
using CounselLink.Erp.Data;

namespace CounselLink.Erp.Resource;

internal static class DirectorEligibility
{
    private static readonly string[] Departments=["SHAS","SACE","SECAP","SABH","BES"];
    private static readonly string[] Roster=["EMP0301","EMP0302","EMP0303","EMP0304","EMP0305","EMP0306"];
    internal sealed record Request(string? ActorAccessToken, string? EmployeeId, string? Department, int Year,
        string? Program, int? Grade, string? Capability, Guid CorrelationId);
    private sealed record Employment(string EmployeeId,string FirstName,string LastName,string? MiddleName,
        string Office,string Status,DateTime EffectiveFrom,DateTime? EffectiveTo,bool OfficeActive);

    internal static async Task<IResult> Read(Request request, ResourceIdentity identity, ErpDatabase database,
        SyntheticFixture fixture, CancellationToken ct, bool useBridgeCalendar = false)
    {
        var actor=await identity.Authenticate(request.ActorAccessToken,AuthorityHost.CounselingAudience);
        if (actor is null) return Results.Unauthorized();
        var clinical=request.Capability is "clinical_handoff_authorize" or "clinical_handoff_accept";
        if (actor.Student || (clinical ? !Roster.Contains(actor.Id,StringComparer.Ordinal) : actor.Id!="EMP0307"))
            return Results.StatusCode(403);
        if (request.CorrelationId==Guid.Empty || request.Department is null || !Departments.Contains(request.Department,StringComparer.Ordinal) ||
            request.Year!=(useBridgeCalendar ? (fixture.AsOf.Month >= 8 ? fixture.AsOf.Year : fixture.AsOf.Year - 1) : fixture.PilotYear) || request.Program is { Length:>10 or 0 } ||
            request.EmployeeId is not null && !ResourceGate.ValidId(request.EmployeeId) ||
            request.Grade is <1 or >12 ||
            request.Capability is not ("director_roster" or "director_eligibility_write" or "director_assignments" or
                "director_assignment_write" or "director_coverage_write" or "director_coverage_read" or
                "director_intake_allocate" or "director_appointment_transfer" or "director_work_review" or
                "director_student_id_read" or "director_confirmed_work_read" or "director_confirmed_appointment_transfer" or
                "director_workload_read" or "director_aggregate" or "director_audit_read" or "director_case_transfer" or
                "clinical_handoff_authorize" or "clinical_handoff_accept" or "director_schedule_read" or "director_schedule_write"))
            return Results.BadRequest();
        var asOf=fixture.AsOf.ToDateTime(TimeOnly.MinValue);
        var subjects=new[] { actor.Id,request.EmployeeId ?? actor.Id };
        var work=await database.QueryAsync<Employment>("""
            SELECT e.EmployeeId,p.FirstName,p.LastName,p.MiddleName,o.OfficeCode AS Office,s.EmploymentStatus AS Status,
                   s.EffectiveFrom,s.EffectiveTo,o.IsActive AS OfficeActive
            FROM directory.Employee e JOIN directory.Person p ON p.PersonId=e.PersonId
            JOIN directory.EmployeeServicePeriod s ON s.EmployeeId=e.EmployeeId
            JOIN directory.Office o ON o.OfficeId=s.OfficeId
            WHERE e.EmployeeId IN @Subjects AND s.EffectiveFrom<=@AsOf AND (s.EffectiveTo IS NULL OR s.EffectiveTo>@AsOf);
            """,new { Subjects=subjects,AsOf=asOf },ct);
        var caller=work.SingleOrDefault(item=>item.EmployeeId==actor.Id);
        if (caller is not { Office:"GUIDANCE",OfficeActive:true,Status:"ACTIVE" } ||
            !await identity.RecordLive(actor,"director_eligibility_facts")) return Results.StatusCode(403);
        var dimension=await database.QueryAsync<int>("""
            SELECT COUNT(*) FROM academic.Department d
            WHERE d.DepartmentCode=@Department
              AND EXISTS(SELECT 1 FROM academic.SchoolYear y WHERE y.StartYear=@Year AND y.StartDate<=@AsOf AND y.EndDate>=@AsOf)
              AND ((@Program IS NULL AND @Grade IS NULL) OR EXISTS(
                  SELECT 1 FROM academic.Program p JOIN academic.ProgramStage s ON s.ProgramId=p.ProgramId
                  WHERE p.DepartmentId=d.DepartmentId AND (@Program IS NULL OR p.ProgramCode=@Program)
                     AND (@Grade IS NULL OR s.GradeOrYearLevel=@Grade)));
            """,new { request.Department,request.Year,request.Program,request.Grade,AsOf=asOf },ct);
        if (dimension.Single()!=1) return Results.NotFound();
        if (request.EmployeeId is null) return Results.Ok(new { request.CorrelationId,asOf=fixture.AsOf,eligible=false });
        var candidate=work.SingleOrDefault(item=>item.EmployeeId==request.EmployeeId);
        if (candidate is not { Office:"GUIDANCE",OfficeActive:true }) return Results.NotFound();
        var handoff=clinical || request.Capability=="director_case_transfer";
        Guid? accountId=null;
        if (handoff)
            accountId=(await database.QueryAsync<Guid>("""
                SELECT a.AccountId FROM auth.Account a JOIN [identity].UserAccount u ON u.AccountID=a.AccountId
                WHERE a.EmployeeId=@EmployeeId AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED';
                """,new {candidate.EmployeeId},ct)).Select(id=>(Guid?)id).SingleOrDefault();
        var accountEligible=true;
        if (request.Capability is "director_intake_allocate" or "director_appointment_transfer" or "director_coverage_read")
            accountEligible=(await database.QueryAsync<int>("""
                SELECT COUNT(*) FROM auth.Account a JOIN [identity].UserAccount u ON u.AccountID=a.AccountId
                WHERE a.EmployeeId=@EmployeeId AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED';
                """,new {candidate.EmployeeId},ct)).Single()==1;
        return Results.Ok(new
        {
            request.CorrelationId,asOf=fixture.AsOf,candidate.EmployeeId,candidate.FirstName,candidate.LastName,candidate.MiddleName,
            candidate.Office,candidate.Status,candidate.EffectiveFrom,candidate.EffectiveTo,
            eligible=Roster.Contains(candidate.EmployeeId,StringComparer.Ordinal) && candidate.Status=="ACTIVE" && accountEligible &&
                (!handoff || accountId.HasValue),accountId,
            designation="accepted_phase5a_counselor_cohort"
        });
    }
}
