using System.Data;

namespace CounselLink.API.Authorization;

internal sealed record DirectorEmployee(string EmployeeId,string DisplayName,bool Eligible,string? Ineligibility);

internal sealed partial class DirectorManagement
{
    private const string OnboardCounselor="onboard_counselor";
    private const string MoveCounselor="move_counselor_department";
    private const string RemoveCounselor="remove_counselor_assignment";
    private static bool PersonnelCommand(DirectorCommand c) =>
        c.Operation is OnboardCounselor or MoveCounselor or RemoveCounselor;

    private static bool ValidPersonnelCommand(DirectorCommand c)
    {
        if (!AuthorityClient.ValidId(c.EmployeeId) || c.EmployeeId=="EMP0307" ||
            c.From==default || c.Destination is not null) return false;
        if (c.Operation!=RemoveCounselor && (c.Program!=null ||
            ((c.TargetDepartment ?? c.Department)=="BES" ? c.Grade is not (>=7 and <=12) : c.Grade!=null))) return false;
        if (c.Operation==OnboardCounselor)
            return c.To>c.From && c.Id is null && c.ExpectedVersion is null && c.TargetDepartment is null;
        if (c.Id is not >0 || c.ExpectedVersion is not { Length:16 } ||
            !c.ExpectedVersion.All(char.IsAsciiHexDigit)) return false;
        return c.Operation switch
        {
            MoveCounselor => c.To>c.From && ManagementStore.Departments.Contains(c.TargetDepartment) &&
                c.TargetDepartment!=c.Department,
            RemoveCounselor => c.To is null && c.TargetDepartment is null,
            _ => false
        };
    }

    private Task<IResult> SearchPersonnel(HttpContext http,int year,string department,string q)
    {
        q=q.Trim();
        if (year!=calendar.Year || !ManagementStore.Departments.Contains(department) ||
            q.Length is <2 or >50 || q.Any(char.IsControl))
            return Task.FromResult<IResult>(Results.BadRequest());
        http.Response.Headers.CacheControl="no-store";
        return Within(http,false,async (store,request,ct) =>
        {
            store.Schoolwide=true;
            await store.Grants(request.Actor.Account,Assignments,year,[department]);
            await store.Grants(request.Actor.Account,Eligibility,year,[department]);
            var facts=await authority.DirectorFacts(request.Token,null,department,year,null,null,Assignments,ct);
            if (facts is null) return Results.NotFound();
            var rows=await store.Many<DirectorEmployee>(
                "EXEC clauth.SearchDirectorEmployees @account,@year,@department,@day,@q;",
                new { request.Actor.Account, year, department, day=ManagementStore.Day(facts.AsOf), q });
            return Results.Ok(new { items=rows });
        });
    }

    private async Task<DirectorFact> AuthorizePersonnel(ManagementStore store,VerifiedRequest request,DirectorCommand c,
        CancellationToken ct)
    {
        store.Schoolwide=true;
        var department=c.TargetDepartment ?? c.Department;
        await store.Grants(request.Actor.Account,Assignments,c.Year,[c.Department,department]);
        if (c.Operation==OnboardCounselor)
            await store.Grants(request.Actor.Account,Eligibility,c.Year,[c.Department]);
        if (department!=c.Department &&
            await authority.DirectorFacts(request.Token,null,c.Department,c.Year,null,null,Assignments,ct) is null)
            throw new ManagementFailure(404,"resource_not_found");
        // ERP validates the Director and scope. Onboarding and moves verify the subject in signed SQL.
        // Removal is based on the recorded responsibility, including for employees outside the pilot cohort.
        var fact=await authority.DirectorFacts(request.Token,null,department,c.Year,c.Program,c.Grade,Assignments,ct);
        if (fact is null) throw new ManagementFailure(404,"resource_not_found");
        var from=ManagementStore.Day(c.From);
        if (c.Year!=store.Year || c.From<fact.AsOf || from<store.Start || from>=store.End ||
            c.To.HasValue && ManagementStore.Day(c.To.Value)>store.End)
            throw new ManagementFailure(409,"effective_period_invalid");
        await EmployeeGrants(store,request,Assignments,c.Year,c.EmployeeId,fact.AsOf,c.Department,c.Operation==MoveCounselor);
        return fact;
    }

    private async Task<long?> ChangePersonnel(ManagementStore store,VerifiedRequest request,DirectorCommand c,
        bool apply,CancellationToken ct)
    {
        var fact=await AuthorizePersonnel(store,request,c,ct);
        ResponsibilityRow? old=null;
        if (c.Id.HasValue)
        {
            old=await store.Responsibility(c.Id.Value);
            if (old is null || old.Department!=c.Department || old.EmployeeId!=c.EmployeeId ||
                old.SchoolYear!=store.Start || (c.Operation==RemoveCounselor && (old.Program!=c.Program || old.Grade!=c.Grade)))
                throw new ManagementFailure(404,"resource_not_found");
            ManagementStore.Expect(old.Version,c.ExpectedVersion);
            var from=ManagementStore.Day(c.From);
            if (from<old.EffectiveFrom || from>=old.EffectiveTo)
                throw new ManagementFailure(409,"effective_period_invalid");
            await store.EnsureClear(c.EmployeeId,from);
            await store.NoDependentCoverage(old.Id,from);
            if (c.Operation==RemoveCounselor)
            {
                if (apply) await store.Execute("EXEC clauth.EndDirectorResponsibility @Id=@Id,@from=@from;",new { old.Id,from });
                return old.Id;
            }
        }
        var destination=c.TargetDepartment ?? c.Department;
        if (await store.One<int>("""
            SELECT COUNT(*) FROM clauth.ResponsibilityPeriod WITH(HOLDLOCK)
            WHERE SchoolYear=@Start AND Department=@destination AND (@Id IS NULL OR Id<>@Id)
              AND (@destination<>'BES' OR (EmployeeId=@EmployeeId AND (Grade IS NULL OR Grade=@Grade)))
              AND EffectiveFrom<@until AND EffectiveTo>@beginning AND EffectiveFrom<EffectiveTo;
            """,new {store.Start,destination,c.Id,c.EmployeeId,c.Grade,beginning=ManagementStore.Day(c.From),until=ManagementStore.Day(c.To!.Value)})!=0)
            throw new ManagementFailure(409,"overlapping_primary");
        return await store.One<long?>("""
            EXEC clauth.SetDirectorPersonnel @account,@employee,@year,@department,@targetDepartment,
                @program,@grade,@from,@until,@day,@id,@version,@apply,@changeScope,@sourceProgram,@sourceGrade;
            """,new { request.Actor.Account,employee=c.EmployeeId,year=c.Year,c.Department,c.TargetDepartment,
                c.Program,c.Grade,from=ManagementStore.Day(c.From),until=ManagementStore.Day(c.To!.Value),
                day=ManagementStore.Day(fact.AsOf),c.Id,version=c.ExpectedVersion,apply,
                changeScope=c.Operation==MoveCounselor,sourceProgram=old?.Program,sourceGrade=old?.Grade });
    }

    private static ManagementFailure? PersonnelError(int number) => number switch
    {
        56602 => new(403,"operation_forbidden"),
        56603 => new(409,"guidance_service_required"),
        56604 => new(409,"eligibility_transition_required"),
        56605 => new(409,"overlapping_primary"),
        56606 => new(409,"effective_period_invalid"),
        56607 => new(409,"assignment_version_conflict"),
        56608 => new(409,"employee_name_unrepresentable"),
        56609 => new(400,"invalid_input"),
        _ => null
    };
}
