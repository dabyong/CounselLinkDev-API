using System.Security.Cryptography;
using System.Text;

namespace CounselLink.API.Authorization;

internal static class PortalContext
{
    internal static bool Workload(HttpRequest request, IConfiguration config)
    {
        var expected=config["Phase5E:ContextSecret"];
        return expected is { Length: >=32 and <=256 } && request.Headers["X-CL-Portal-Workload"].Count==1 &&
            request.Headers["X-CL-Portal-Workload"][0] is { Length: >=32 and <=256 } presented &&
            CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(expected)),
                SHA256.HashData(Encoding.UTF8.GetBytes(presented)));
    }

    internal static async Task<IResult> Read(HttpContext http,AuthorityClient authority,CounselingScope scope,RequestAudit audit,CancellationToken ct)
    {
        var request=PolicyGate.Get(http);
        var actor=request.Actor;
        var mode="student";
        string[] capabilities=["appointments.self","booking.self","notifications.self"];
        string[] managementDepartments=[];
        PortalAssignment[] assignments=[];
        var directTransfers=ConfirmedTransfers.Enabled(http.RequestServices.GetRequiredService<IConfiguration>());
        string[] transferDepartments=[];
        int? transferYear=null;
        if (!actor.Student)
        {
            var service=await authority.Facts(request.Token,"employee_service",actor.Id,ct);
            if (service is null) return Results.StatusCode(503);
            if (!CounselingScope.Active(service)) return Results.StatusCode(403);
            var year=CounselingScope.AcademicYear(service.AsOf);
            var projection=CounselLink.Hosting.RestrictedRuntime.DirectorRevision(http.RequestServices.GetRequiredService<IConfiguration>())
                ? await scope.PortalDirectorScope(actor.Account,year,ct) : null;
            Task<string[]> DepartmentsForPortal(string capability,int schoolYear,CancellationToken token) =>
                projection is null ? scope.GrantedDepartments(actor.Account,capability,schoolYear,token)
                    : Task.FromResult(projection[capability].ToArray());
            var management=await DepartmentsForPortal("portal_director",year,ct);
            if (management.Length>0)
            {
                mode="director";
                managementDepartments=ManagementStore.Departments.Intersect(management,StringComparer.Ordinal).ToArray();
                var controls=new List<string>();
                foreach (var (grant,label) in new[] { ("director_roster","roster.read"),("director_assignments","assignments.read"),("director_aggregate","reports.aggregate") })
                    if ((await DepartmentsForPortal(grant,year,ct)).Intersect(management,StringComparer.Ordinal).Any())
                        controls.Add(label);
                capabilities=controls.ToArray();
                // Advisory projection only. The direct command still performs its own live, locked authorization.
                // Preserve the current fictional Director restriction; never derive permission from the UI.
                if (directTransfers && actor.Id=="EMP0307")
                {
                    var read=await DepartmentsForPortal("director_confirmed_work_read",year,ct);
                    var write=await DepartmentsForPortal(ConfirmedTransfers.Capability,year,ct);
                    var candidates=managementDepartments.Intersect(read,StringComparer.Ordinal).Intersect(write,StringComparer.Ordinal);
                    // Limit independent loopback requests. Keep both live checks in order per department.
                    using var slots=new SemaphoreSlim(projection is null ? 1 : 2);
                    async Task<string?> Verify(string department)
                    {
                        await slots.WaitAsync(ct);
                        try
                        {
                            if (await authority.DirectorFacts(request.Token,null,department,year,null,null,"director_confirmed_work_read",ct) is null)
                                return null;
                            return await authority.DirectorFacts(request.Token,null,department,year,null,null,ConfirmedTransfers.Capability,ct)
                                is null ? null : department;
                        }
                        finally { slots.Release(); }
                    }
                    transferDepartments=(await Task.WhenAll(candidates.Select(Verify))).OfType<string>().ToArray();
                    if (transferDepartments.Length>0) transferYear=year;
                }
            }
            else
            {
                if (!await scope.Roster(actor.Id,service.AsOf,ct)) return Results.StatusCode(403);
                assignments=(await scope.Assignments(actor.Id,service.AsOf,ct)).Where(a=>a.Year==new DateTime(year,8,1))
                    .Select(a=>new PortalAssignment(DateOnly.FromDateTime(a.Year),a.Department,a.Program,a.Grade)).ToArray();
                mode=assignments.Length==0 ? "unassignedCounselor" : "counselor";
                var controls=new List<string> { "assignments.self" };
                if (assignments.Length>0)
                {
                    controls.AddRange(["appointments.cases","schedule.self","reports.cases"]);
                    foreach (var (grant,label) in new[] { ("clinical_read","clinical.read"),("clinical_completion","clinical.complete"),
                        ("clinical_followup","clinical.followup"),("clinical_handoff_authorize","clinical.handoff.authorize"),
                        ("clinical_handoff_accept","clinical.handoff.accept"),("legacy_clinical_write","clinical.assessments.write") })
                        if ((await scope.GrantedDepartments(actor.Account,grant,year,ct))
                            .Intersect(assignments.Select(a=>a.DepartmentCode),StringComparer.Ordinal).Any()) controls.Add(label);
                }
                capabilities=controls.ToArray();
            }
        }
        await audit.Write(http,"portal-context","allowed",actor);
        return Results.Ok(new { mode,capabilities,assignments,managementDepartments,rev11=new {
            inboxAvailable=directTransfers && mode is ("student" or "counselor" or "unassignedCounselor"),
            directorYear=transferYear,directorDepartments=transferDepartments
        } });
    }

    private sealed record PortalAssignment(DateOnly SchoolYearStart,string DepartmentCode,string? ProgramCode,int? GradeOrYearLevel);
}
