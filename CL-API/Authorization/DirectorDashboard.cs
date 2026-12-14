using System.Data;

namespace CounselLink.API.Authorization;

internal sealed record DashboardYear(int Year, DateTime StartDate, DateTime EndDate)
{
    public string Label => FormattableString.Invariant($"SY {Year}–{EndDate.Year}");
}
internal sealed record DashboardPeriod(int Year, string ProgramLevel, string PeriodKind, DateTime StartDate, DateTime EndDate);
internal sealed record DashboardDepartment(int Year, string Department);
internal sealed record DashboardAssignment(string EmployeeId, string DisplayName, string Department);
internal sealed record DashboardWork(string? EmployeeId, int Requested, int Confirmed, int UnresolvedRescheduled,
    int Monitoring, int FollowUps);

internal sealed partial class DirectorManagement
{
    private const string DashboardCapability = "director_workload_read";
    private const string AggregateCapability = "director_aggregate";

    private static void MapDashboard(RouteGroupBuilder group)
    {
        group.MapGet("/academic-years", (HttpContext http, string? view, DirectorManagement service) =>
            service.ReadDashboardYears(http, view ?? "workload"));
        group.MapGet("/dashboard", (HttpContext http, int year, string department, DateOnly? asOfDate,
            DirectorManagement service) => service.ReadDashboard(http, year, department, asOfDate, aggregate: false));
        group.MapGet("/reports/aggregate-scope", (HttpContext http, int year, string department,
            DirectorManagement service) => service.ReadDashboard(http, year, department, null, aggregate: true));
    }

    private Task<IResult> ReadDashboardYears(HttpContext http, string view)
    {
        if (view is not ("workload" or "aggregate"))
            return DashboardError(400, "invalid_input");

        return WithDashboardScope(http, view == "workload" ? DashboardCapability : AggregateCapability,
            null, async (store, _, grants) =>
        {
            var grantedYears = grants.Select(row => row.Year).Distinct().ToArray();
            var years = await store.DashboardYears(grantedYears);
            var periods = await store.DashboardPeriods(grantedYears);
            return Results.Ok(new
            {
                view,
                years = years.Select(year => new
                {
                    academicYear = year.Year,
                    academicYearLabel = year.Label,
                    startDate = DateOnly.FromDateTime(year.StartDate),
                    endDateExclusive = DateOnly.FromDateTime(year.EndDate),
                    authorizedDepartments = Departments(grants, year.Year),
                    periods = periods.Where(period => period.Year == year.Year).Select(period => new
                    {
                        period.ProgramLevel,
                        period.PeriodKind,
                        startDate = DateOnly.FromDateTime(period.StartDate),
                        endDateExclusive = DateOnly.FromDateTime(period.EndDate)
                    })
                })
            });
        });
    }

    private Task<IResult> ReadDashboard(HttpContext http, int year, string department, DateOnly? asOfDate, bool aggregate)
    {
        if (year is < 1900 or > 2199 || department.Length is < 1 or > 10 ||
            department.Any(character => character is < 'A' or > 'Z') && department != "All")
            return DashboardError(400, "invalid_input");

        return WithDashboardScope(http, aggregate ? AggregateCapability : DashboardCapability,
            year, async (store, authorityDay, grants) =>
        {
            var authorizedDepartments = Departments(grants, year);
            var applied = department == "All" ? authorizedDepartments : [department];
            if (applied.Except(authorizedDepartments, StringComparer.Ordinal).Any())
                return Results.Json(new { code = "operation_forbidden" }, statusCode: 403);

            var configured = (await store.DashboardYears([year])).Single();
            var day = asOfDate is { } date ? ManagementStore.Day(date) :
                authorityDay < configured.EndDate ? authorityDay : configured.EndDate.AddDays(-1);
            if (!aggregate && (day < configured.StartDate || day >= configured.EndDate || day > authorityDay))
                return Results.Json(new { code = "as_of_out_of_range" }, statusCode: 400);

            var asOf = await store.DashboardTime();
            var care = !aggregate && CareEnabled(http);
            var work = await store.DashboardWorkload(configured, applied, asOf.DateTime, care);
            var scope = new { type = department == "All" ? "all" : "department", departments = applied };
            var appointments = AppointmentCounts(work);
            var unallocated = AppointmentCounts(work.Where(row => row.EmployeeId is null));
            if (aggregate)
                return Results.Ok(new
                {
                    academicYear = year, academicYearLabel = configured.Label, scope, authorizedDepartments,
                    asOf, appointments, unallocatedAppointments = unallocated.TotalActive
                });

            var roster = (await store.DashboardRoster(configured, applied, day))
                .GroupBy(row => row.EmployeeId, StringComparer.Ordinal).ToArray();
            var activeIds = roster.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
            var byEmployee = work.Where(row => row.EmployeeId is not null)
                .ToLookup(row => row.EmployeeId!, StringComparer.Ordinal);
            var outsideRoster = work.Where(row => row.EmployeeId is not null && !activeIds.Contains(row.EmployeeId)).ToArray();
            return Results.Ok(new
            {
                academicYear = year, academicYearLabel = configured.Label, scope, authorizedDepartments,
                asOf, rosterAsOfDate = DateOnly.FromDateTime(day),
                activeCounselorCount = roster.Length, appointments, unallocatedAppointments = unallocated.TotalActive,
                unallocatedAppointmentCounts = unallocated,
                activeMonitoringCases = care ? work.Sum(row => row.Monitoring) : (int?)null,
                pendingFollowUps = care ? work.Sum(row => row.FollowUps) : (int?)null,
                outsideActiveRoster = new
                {
                    appointments = AppointmentCounts(outsideRoster),
                    activeMonitoringCases = care ? outsideRoster.Sum(row => row.Monitoring) : (int?)null,
                    pendingFollowUps = care ? outsideRoster.Sum(row => row.FollowUps) : (int?)null
                },
                counselors = roster.Select(group => new
                {
                    employeeId = group.Key, displayName = group.First().DisplayName,
                    departments = group.Select(row => row.Department).ToArray(),
                    appointments = AppointmentCounts(byEmployee[group.Key]),
                    activeMonitoringCases = care ? byEmployee[group.Key].Sum(row => row.Monitoring) : (int?)null,
                    pendingFollowUps = care ? byEmployee[group.Key].Sum(row => row.FollowUps) : (int?)null
                }).ToArray()
            });
        });
    }

    private Task<IResult> WithDashboardScope(HttpContext http, string capability, int? year,
        Func<ManagementStore, DateTime, DashboardDepartment[], Task<IResult>> query) =>
        Within(http, false, async (store, request, ct) =>
        {
            var today = await RequireDirectorService(store, request, ct);
            var grants = (await store.DashboardDepartments(request.Actor.Account, capability, year)).ToArray();
            if (grants.Length == 0)
                throw new ManagementFailure(403, "operation_forbidden");
            return await query(store, today, grants);
        }, isolation: IsolationLevel.Serializable);

    private async Task<DateTime> RequireDirectorService(ManagementStore store, VerifiedRequest request, CancellationToken ct)
    {
        var service = await authority.Facts(request.Token, "employee_service", request.Actor.Id, ct);
        if (service is null)
            throw new ManagementFailure(503, "authorization_unavailable");
        var today = ManagementStore.Day(service.AsOf);
        if (!CounselingScope.Active(service) || !await store.DashboardDirector(request.Actor.Id, today))
            throw new ManagementFailure(403, "operation_forbidden");
        return today;
    }

    private static string[] Departments(IEnumerable<DashboardDepartment> grants, int year) =>
        grants.Where(grant => grant.Year == year).Select(grant => grant.Department).ToArray();

    private sealed record Counts(int Requested, int Confirmed, int UnresolvedRescheduled)
    {
        public int TotalActive => Requested + Confirmed + UnresolvedRescheduled;
    }

    private static Counts AppointmentCounts(IEnumerable<DashboardWork> work) =>
        new(work.Sum(row => row.Requested), work.Sum(row => row.Confirmed), work.Sum(row => row.UnresolvedRescheduled));

    private static Task<IResult> DashboardError(int status, string code) =>
        Task.FromResult(Results.Json(new { code }, statusCode: status));
}

internal sealed partial class ManagementStore
{
    internal Task<DateTimeOffset> DashboardTime() =>
        One<DateTimeOffset>("SELECT SWITCHOFFSET(SYSDATETIMEOFFSET(), '+08:00');");

    internal Task<bool> DashboardDirector(string employee, DateTime day) => One<bool>("""
        SELECT CONVERT(bit,CASE WHEN COUNT(*) = 1 AND MAX(o.OfficeCode) = 'GUIDANCE'
            AND MAX(CONVERT(int,o.IsActive)) = 1 AND MAX(s.EmploymentStatus) = 'ACTIVE' THEN 1 ELSE 0 END)
        FROM directory.EmployeeServicePeriod s JOIN directory.Office o ON o.OfficeId=s.OfficeId
        WHERE s.EmployeeId=@employee AND s.EffectiveFrom<=@day AND (s.EffectiveTo IS NULL OR s.EffectiveTo>@day);
        """, new { employee, day });

    internal Task<IEnumerable<DashboardDepartment>> DashboardDepartments(Guid account, string capability, int? year) =>
        Many<DashboardDepartment>("""
            DECLARE @now datetime2 = SYSUTCDATETIME();
            SELECT DISTINCT g.SchoolYearStart AS Year,d.DepartmentCode AS Department
            FROM clauth.PermissionGrant g JOIN clauth.DirectorGrantExpiry expiry ON expiry.GrantId=g.GrantId
            JOIN academic.SchoolYear y ON y.StartYear=g.SchoolYearStart
            JOIN academic.Department d ON d.DepartmentCode COLLATE Latin1_General_100_BIN2=g.DepartmentCode
            WHERE g.AccountId=@account AND g.Capability=@capability
              AND (@year IS NULL OR g.SchoolYearStart=@year)
              AND g.GrantedUtc<=@now AND g.RevokedUtc IS NULL AND expiry.ExpiresUtc>@now
            ORDER BY Year,Department;
            """, new { account, capability, year });

    internal Task<IEnumerable<DashboardYear>> DashboardYears(int[] years) => Many<DashboardYear>("""
        SELECT CONVERT(int,StartYear) AS Year,StartDate,EndDate
        FROM academic.SchoolYear WHERE StartYear IN @years ORDER BY StartYear DESC;
        """, new { years });

    internal Task<IEnumerable<DashboardPeriod>> DashboardPeriods(int[] years) => Many<DashboardPeriod>("""
        SELECT CONVERT(int,y.StartYear) AS Year,p.ProgramLevelCode AS ProgramLevel,p.PeriodKind,p.StartDate,p.EndDate
        FROM academic.SchoolYear y JOIN academic.AcademicPeriod p ON p.SchoolYearID=y.SchoolYearID
        WHERE y.StartYear IN @years ORDER BY y.StartYear DESC,p.ProgramLevelCode,p.StartDate,p.PeriodKind;
        """, new { years });

    internal Task<IEnumerable<DashboardAssignment>> DashboardRoster(DashboardYear year, string[] departments, DateTime day) =>
        Many<DashboardAssignment>("""
            SELECT DISTINCT scope.EmployeeId, CONCAT_WS(N' ',p.FirstName,p.MiddleName,p.LastName,p.SuffixName) AS DisplayName,
                scope.Department
            FROM clauth.EffectiveCounselorScope(@day) scope
            JOIN dbo.Counselor c ON c.EmployeeID=scope.EmployeeId
            JOIN directory.Employee e ON e.EmployeeId=scope.EmployeeId COLLATE Latin1_General_100_BIN2
            JOIN directory.Person p ON p.PersonId=e.PersonId
            WHERE scope.SchoolYear=@StartDate AND scope.Department IN @departments
              AND EXISTS (
                SELECT 1 FROM directory.EmployeeServicePeriod s JOIN directory.Office o ON o.OfficeId=s.OfficeId
                WHERE s.EmployeeId=e.EmployeeId AND s.EffectiveFrom<=@day AND (s.EffectiveTo IS NULL OR s.EffectiveTo>@day)
                HAVING COUNT(*)=1 AND MAX(o.OfficeCode)='GUIDANCE' AND MAX(CONVERT(int,o.IsActive))=1
                    AND MAX(s.EmploymentStatus)='ACTIVE')
            ORDER BY scope.EmployeeId,scope.Department;
            """, new { year.StartDate, departments, day });

    internal Task<IEnumerable<DashboardWork>> DashboardWorkload(DashboardYear year, string[] departments,
        DateTime nowPh, bool care) => Many<DashboardWork>("""
        WITH Scoped AS (
            SELECT a.AppointmentId,a.EmployeeId,a.AppointmentStatusId,a.AttendanceStatusId,a.AppointmentDate,
                   a.InitialAppointmentId,a.ParentAppointmentId,e.StudentId,e.OriginalEmployeeId,e.Source
            FROM clauth.AppointmentScopeEvidence e
            JOIN dbo.Appointment a ON a.AppointmentId=e.AppointmentId AND a.IDNumber=e.StudentId
                 AND a.ProgramOrCourse=e.Program AND a.GradeOrYearLevel=e.Grade
            WHERE e.SchoolYear=@StartDate AND e.Department IN @departments
              AND a.AppointmentDate>=@StartDate AND a.AppointmentDate<@EndDate
        ), Appointments AS (
            SELECT a.EmployeeId,a.AppointmentStatusId
            FROM Scoped a
            OUTER APPLY (
                SELECT TOP (1) h.Id,h.NewOwner FROM clauth.AppointmentOwnerEvent h
                WHERE h.AppointmentId=a.AppointmentId ORDER BY h.Id DESC
            ) owner
            WHERE a.AttendanceStatusId=1 AND
                  (a.EmployeeId=COALESCE(owner.NewOwner,a.OriginalEmployeeId) OR
                   a.EmployeeId IS NULL AND owner.Id IS NULL AND a.Source='student_intake')
              AND (a.AppointmentStatusId IN (1,2) OR a.AppointmentStatusId=4 AND
                  (EXISTS (SELECT 1 FROM dbo.AppointmentSchedule s
                           WHERE s.AppointmentId=a.AppointmentId AND s.IsAcceptedByStudent=0)
                   OR EXISTS (SELECT 1 FROM dbo.fnCL_ActiveV2Reservations(@nowPh) v
                              WHERE v.AppointmentId=a.AppointmentId)))
        )
        SELECT EmployeeId,SUM(Requested) AS Requested,SUM(Confirmed) AS Confirmed,
               SUM(UnresolvedRescheduled) AS UnresolvedRescheduled,SUM(Monitoring) AS Monitoring,SUM(FollowUps) AS FollowUps
        FROM (
            SELECT EmployeeId,CASE WHEN AppointmentStatusId=1 THEN 1 ELSE 0 END AS Requested,
                CASE WHEN AppointmentStatusId=2 THEN 1 ELSE 0 END AS Confirmed,
                CASE WHEN AppointmentStatusId=4 THEN 1 ELSE 0 END AS UnresolvedRescheduled,
                0 AS Monitoring,0 AS FollowUps
            FROM Appointments
        """ + (care ? DashboardCareSql : "") + """
        ) totals GROUP BY EmployeeId ORDER BY EmployeeId;
        """, new { year.StartDate, year.EndDate, departments, nowPh });

    private const string DashboardCareSql = """

        UNION ALL
        SELECT EmployeeId,0,0,0,1,0 FROM (
            SELECT DISTINCT a.AppointmentId,COALESCE(r.CurrentOwner,s.EmployeeId) AS EmployeeId
            FROM Scoped a
            JOIN dbo.CounselingSession s ON s.AppointmentId=a.AppointmentId AND s.IDNumber=a.StudentId
            JOIN dbo.StudentAssessment b ON b.SessionId=s.SessionId AND b.IsForMonitoring=1
            LEFT JOIN clauth.CaseResponsibility r ON r.CaseId=a.AppointmentId
            WHERE a.InitialAppointmentId IS NULL AND a.ParentAppointmentId IS NULL
              AND a.AppointmentStatusId=3 AND a.AttendanceStatusId=2
              AND (r.CaseId IS NOT NULL OR s.EmployeeId=a.EmployeeId)
        ) monitors
        UNION ALL
        SELECT COALESCE(m.CurrentOwner,s.EmployeeId),0,0,0,0,1
        FROM Scoped a
        JOIN dbo.CounselingSession s ON s.AppointmentId=a.AppointmentId AND s.IDNumber=a.StudentId
        JOIN dbo.StudentAssessment b ON b.SessionId=s.SessionId
        JOIN dbo.SessionFollowUp f ON f.AssessmentId=b.AssessmentId AND f.OriginalAppointmentId=a.AppointmentId
            AND f.FollowUpStatus='Pending'
        LEFT JOIN clauth.ManagedFollowUpResponsibility m ON m.FollowUpId=f.FollowUpId AND m.CaseId=a.AppointmentId
        WHERE a.InitialAppointmentId IS NULL AND a.ParentAppointmentId IS NULL
          AND a.AppointmentStatusId=3 AND a.AttendanceStatusId=2

        """;
}
