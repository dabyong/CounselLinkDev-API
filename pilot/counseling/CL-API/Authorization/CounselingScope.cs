using System.Data;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using CounselLink.API.Data;
using Dapper;

namespace CounselLink.API.Authorization;

internal sealed record Assignment(string Department, string? Program, int? Grade, DateTime Year);
internal sealed record ScopedCase(int AppointmentId, string Student);
internal sealed record BookingAssignment(string Employee, string Department, string? Program, int? Grade, DateTime Year);
internal sealed record ProposalParticipation(int HistoryId, string Student, DateTime OriginalStart,
    int? Enrollment, string? Department, string? Program, int? Grade);
internal enum ChildSelector { Session, Assessment, FollowUp, Decision }

internal sealed class CounselingScope(IDbConnectionFactory connections)
{
    internal static int AcademicYear(DateOnly date) => date.Month >= 8 ? date.Year : date.Year - 1;

    internal static bool Active(ErpFacts? facts) => facts?.Service is { Status: "ACTIVE" } service &&
        service.EffectiveFrom <= facts.AsOf && (service.EffectiveTo is null || facts.AsOf < service.EffectiveTo);

    internal async Task<bool> Roster(string employee, DateOnly day, CancellationToken ct)
    {
        using var db = connections.CreateConnection();
        return await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM clauth.EligibilityPeriod WITH(HOLDLOCK)
            WHERE EmployeeID=@Employee AND State='ACTIVE' AND EffectiveFrom<=@Day AND (EffectiveTo IS NULL OR EffectiveTo>@Day);
            """, new { Employee = Id(employee), Day=day.ToDateTime(TimeOnly.MinValue) }, cancellationToken: ct)) == 1;
    }

    internal async Task<Assignment[]> Assignments(string employee, DateOnly day, CancellationToken ct, bool booking = false)
    {
        using var db = connections.CreateConnection();
        return (await db.QueryAsync<Assignment>(new CommandDefinition("""
            SELECT DISTINCT Department,Program,Grade,SchoolYear AS Year
            FROM clauth.EffectiveCounselorScope(@Day) WHERE EmployeeID=@Employee AND (@Booking=0 OR CanBook=1);
            """, new { Employee=Id(employee), Day=day.ToDateTime(TimeOnly.MinValue), Booking=booking }, cancellationToken: ct))).ToArray();
    }

    internal async Task<Assignment[]> HistoricalAssignments(string employee, DateTime day, CancellationToken ct)
    {
        using var db=connections.CreateConnection();
        return (await db.QueryAsync<Assignment>(new CommandDefinition("""
            SELECT Department,Program,Grade,SchoolYear AS Year FROM clauth.ResponsibilityPeriod
            WHERE EmployeeId=@Employee AND EffectiveFrom<=@Day AND EffectiveTo>@Day AND LegacyAssignmentId IS NOT NULL;
            """,new { Employee=Id(employee), Day=day.Date },cancellationToken:ct))).ToArray();
    }

    internal async Task<bool> HasGrant(Guid account, string capability, int year, string department, CancellationToken ct)
    {
        using var db = connections.CreateConnection();
        return await db.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT COUNT(*) FROM clauth.PermissionGrant g WITH(HOLDLOCK)
            LEFT JOIN clauth.DirectorGrantExpiry e ON e.GrantId=g.GrantId
            WHERE AccountID=@Account AND Capability=@Capability AND SchoolYearStart=@Year AND DepartmentCode=@Department
              AND GrantedUtc<=SYSUTCDATETIME() AND RevokedUtc IS NULL AND (e.GrantId IS NULL OR e.ExpiresUtc>SYSUTCDATETIME());
            """, new { Account = account, Capability = capability, Year = year, Department = department }, cancellationToken: ct)) == 1;
    }

    // One live scope projection per portal request. Never shared across sessions or requests.
    internal async Task<ILookup<string,string>> PortalDirectorScope(Guid account,int year,CancellationToken ct)
    {
        using var db=connections.CreateConnection();
        var rows=await db.QueryAsync<(string Capability,string Department)>(new CommandDefinition("""
            SELECT Capability,DepartmentCode FROM clauth.DirectorScope(@account)
            WHERE SchoolYearStart=@year;
            """,new { account,year },cancellationToken:ct));
        return rows.ToLookup(row=>row.Capability,row=>row.Department,StringComparer.Ordinal);
    }

    internal async Task<string[]> DirectorDepartments(Guid account,string capability,int year,CancellationToken ct)
    {
        using var db=connections.CreateConnection();
        return (await db.QueryAsync<string>(new CommandDefinition("""
            SELECT DepartmentCode FROM clauth.DirectorScope(@account)
            WHERE Capability=@capability AND SchoolYearStart=@year;
            """,new { account,capability,year },cancellationToken:ct))).ToArray();
    }

    internal async Task<string[]> GrantedDepartments(Guid account, string capability, int year, CancellationToken ct)
    {
        using var db = connections.CreateConnection();
        return (await db.QueryAsync<string>(new CommandDefinition("""
            SELECT DepartmentCode FROM clauth.PermissionGrant g WITH(HOLDLOCK)
            LEFT JOIN clauth.DirectorGrantExpiry e ON e.GrantId=g.GrantId
            WHERE AccountID=@Account AND Capability=@Capability AND SchoolYearStart=@Year
              AND GrantedUtc<=SYSUTCDATETIME() AND RevokedUtc IS NULL AND (e.GrantId IS NULL OR e.ExpiresUtc>SYSUTCDATETIME());
            """, new { Account = account, Capability = capability, Year = year }, cancellationToken: ct))).ToArray();
    }

    internal async Task<IEnumerable<dynamic>> AssignmentRows(string employee,DateOnly day,CancellationToken ct)
    {
        using var db = connections.CreateConnection();
        return await db.QueryAsync(new CommandDefinition("""
            SELECT CASE WHEN s.IsReplacement=0 AND r.LegacyAssignmentId IS NOT NULL THEN r.LegacyAssignmentId ELSE -s.Id END AS AssignmentID,
                s.EmployeeId AS EmployeeID,s.Department AS DepartmentID,s.Program AS ProgramID,s.Grade AS YearOrGradeLevel,s.SchoolYear
            FROM clauth.EffectiveCounselorScope(@Day) s JOIN clauth.ResponsibilityPeriod r ON r.Id=s.Id
            WHERE s.EmployeeId=@Employee ORDER BY s.SchoolYear DESC,AssignmentID;
            """, new { Employee=Id(employee),Day=ManagementStore.Day(day) }, cancellationToken: ct));
    }

    internal async Task<string[]> BookingCandidates(EnrollmentFact[] facts, DateOnly day, CancellationToken ct)
    {
        using var db = connections.CreateConnection();
        var scope = await db.QueryAsync<BookingAssignment>(new CommandDefinition("""
            SELECT EmployeeId AS Employee,Department,Program,Grade,SchoolYear AS Year FROM clauth.EffectiveCounselorScope(@Day)
            WHERE CanBook=1 AND Department IN @Departments;
            """, new { Day=day.ToDateTime(TimeOnly.MinValue), Departments=facts.Select(f => f.DepartmentCode).Distinct().ToArray() },
            cancellationToken: ct));
        return scope.Where(a => facts.Any(f => Matches(new Assignment(a.Department,a.Program,a.Grade,a.Year),f)))
            .Select(a => a.Employee).Distinct(StringComparer.Ordinal).ToArray();
    }

    internal async Task<IEnumerable<dynamic>> DirectoryRows(string[] allowed, CancellationToken ct)
    {
        using var db = connections.CreateConnection();
        return await db.QueryAsync(new CommandDefinition("""
            SELECT EmployeeID,FirstName,LastName,MiddleName FROM dbo.Counselor
            WHERE EmployeeID IN @Allowed ORDER BY LastName,FirstName,EmployeeID;
            """, new { Allowed = allowed }, cancellationToken: ct));
    }

    internal async Task<string[]> DirectorRoster(string[] departments, DateOnly day, CancellationToken ct)
    {
        using var db = connections.CreateConnection();
        return (await db.QueryAsync<string>(new CommandDefinition("""
            SELECT DISTINCT EmployeeId FROM clauth.EffectiveCounselorScope(@Day) WHERE Department IN @Departments;
            """, new { Departments=departments, Day=day.ToDateTime(TimeOnly.MinValue) }, cancellationToken: ct))).ToArray();
    }

    internal async Task<IEnumerable<dynamic>> AssignmentRows(DirectorAssignmentView view, CancellationToken ct)
    {
        using var db = connections.CreateConnection();
        return await db.QueryAsync(new CommandDefinition("""
            SELECT CASE WHEN s.IsReplacement=0 AND r.LegacyAssignmentId IS NOT NULL THEN r.LegacyAssignmentId ELSE -s.Id END AS AssignmentID,
                s.EmployeeId AS EmployeeID,s.Department AS DepartmentID,s.Program AS ProgramID,s.Grade AS YearOrGradeLevel,s.SchoolYear
            FROM clauth.EffectiveCounselorScope(@Day) s JOIN clauth.ResponsibilityPeriod r ON r.Id=s.Id
            WHERE s.Department IN @Departments AND s.SchoolYear=@Year ORDER BY DepartmentID,EmployeeID,AssignmentID;
            """, new { view.Departments, Year=new DateTime(view.Year,8,1),Day=ManagementStore.Day(view.AsOf) },cancellationToken:ct));
    }

    internal async Task<bool> HasCurrentCase(string employee, string student, int year, CancellationToken ct)
    {
        using var db = connections.CreateConnection();
        return await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.Appointment WITH(HOLDLOCK)
                WHERE IDNumber=@Student AND EmployeeID=@Employee AND AppointmentDate>=@Start
                  AND AppointmentDate<DATEADD(year,1,@Start) AND AppointmentStatusID IN (1,2,3,4)) THEN 1 ELSE 0 END);
            """, new { Employee = Id(employee), Student = Id(student), Start = new DateTime(year, 8, 1) }, cancellationToken: ct));
    }

    internal async Task<ScopedCase[]> CurrentCases(string? employee, int year, CancellationToken ct,bool managed=false)
    {
        using var db = connections.CreateConnection();
        return (await db.QueryAsync<ScopedCase>(new CommandDefinition("""
            SELECT TOP (257) AppointmentID,IDNumber AS Student FROM dbo.Appointment a WITH(HOLDLOCK)
            WHERE (@Employee IS NULL OR a.EmployeeID=@Employee OR
            """+(managed ? " EXISTS(SELECT 1 FROM clauth.CaseResponsibility r WITH(HOLDLOCK) WHERE r.CaseId=a.AppointmentId AND r.CurrentOwner=@Employee)" : " 1=0")+"""
            ) AND AppointmentDate>=@Start AND AppointmentDate<DATEADD(year,1,@Start)
                AND AppointmentStatusID NOT IN (5,6) ORDER BY AppointmentID;
            """, new { Employee = Id(employee), Start = new DateTime(year,8,1) }, cancellationToken: ct))).ToArray();
    }

    internal async Task<int?> ResolveChild(ChildSelector child, int key, string employee, CancellationToken ct,bool managed=false)
    {
        const string session = """
            SELECT a.AppointmentID FROM dbo.CounselingSession s WITH(HOLDLOCK)
            JOIN dbo.Appointment a WITH(HOLDLOCK) ON a.AppointmentID=s.AppointmentID
               AND a.EmployeeID=s.EmployeeID AND a.IDNumber=s.IDNumber
            """;
        const string assessment = "\nJOIN dbo.StudentAssessment b WITH(HOLDLOCK) ON b.SessionID=s.SessionID";
        const string followUp = """

            JOIN dbo.SessionFollowUp f WITH(HOLDLOCK) ON f.AssessmentID=b.AssessmentID
               AND (f.OriginalAppointmentID IS NULL OR f.OriginalAppointmentID=a.AppointmentID)
               AND (f.FollowUpAppointmentID IS NULL OR EXISTS(SELECT 1 FROM dbo.Appointment linked WITH(HOLDLOCK)
                    WHERE linked.AppointmentID=f.FollowUpAppointmentID AND linked.IDNumber=a.IDNumber
                      AND linked.EmployeeID=a.EmployeeID))
            """;
        var query = child switch
        {
            ChildSelector.Session => session + "\nWHERE s.SessionID=@Key",
            ChildSelector.Assessment => session + assessment + "\nWHERE b.AssessmentID=@Key",
            ChildSelector.FollowUp => session + assessment + followUp + "\nWHERE f.FollowUpID=@Key",
            ChildSelector.Decision => session + assessment + followUp +
                "\nJOIN dbo.FollowUpRescheduleRequest r WITH(HOLDLOCK) ON r.FollowUpID=f.FollowUpID WHERE r.RequestID=@Key",
            _ => throw new ArgumentOutOfRangeException(nameof(child))
        };
        using var db = connections.CreateConnection();
        var owner=managed ? "COALESCE((SELECT r.CurrentOwner FROM clauth.CaseResponsibility r WITH(HOLDLOCK) WHERE r.CaseId=a.AppointmentID), a.EmployeeID)" : "a.EmployeeID";
        return await db.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(query + " AND "+owner+"=@Employee;",
            new { Key = key, Employee = Id(employee) }, cancellationToken: ct));
    }

    internal async Task<ProposalParticipation[]> ProposalHistory(string counselor, int? appointment, CancellationToken ct)
    {
        using var db = connections.CreateConnection();
        return (await db.QueryAsync<ProposalParticipation>(new CommandDefinition("""
            SELECT TOP(257) h.RescheduleHistoryID AS HistoryId,h.ProposalStudentID AS Student,
                           h.OriginalStartDateTime AS OriginalStart,CAST(NULL AS int) AS Enrollment,
                           CAST(NULL AS varchar(10)) AS Department,CAST(NULL AS varchar(10)) AS Program,CAST(NULL AS int) AS Grade
            FROM dbo.AppointmentRescheduleHistory h WITH(HOLDLOCK)
            JOIN dbo.Appointment a WITH(HOLDLOCK) ON a.AppointmentID=h.AppointmentID AND a.IDNumber=h.ProposalStudentID
            WHERE h.ProposalCounselorID=@Employee AND h.OriginalStartDateTime IS NOT NULL
                AND h.Origin IN ('Student','Counselor') AND (@Appointment IS NULL OR h.AppointmentID=@Appointment)
            ORDER BY h.RescheduleHistoryID;
            """, new { Employee = Id(counselor), Appointment = appointment }, cancellationToken: ct))).ToArray();
    }

    internal async Task<ProposalParticipation[]> LegacyHistory(string counselor, CancellationToken ct)
    {
        using var db = connections.CreateConnection();
        return (await db.QueryAsync<ProposalParticipation>(new CommandDefinition("""
            SELECT TOP(257) s.ScheduleID AS HistoryId,e.StudentId AS Student,
                CONVERT(datetime2,e.OriginalDate) AS OriginalStart,e.EnrollmentId AS Enrollment,e.Department,e.Program,e.Grade
            FROM dbo.AppointmentSchedule s
            """ + LegacyHistoryOwner + """
            ORDER BY s.ScheduleID;
            """, new { Employee = Id(counselor) }, cancellationToken: ct))).ToArray();
    }

    // Legacy rows have no author. Require verified original ownership without any intervening owner event.
    internal const string LegacyHistoryOwner = """
        JOIN dbo.Appointment a ON a.AppointmentID=s.AppointmentID
        JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=a.AppointmentID AND e.StudentId=a.IDNumber
        WHERE a.EmployeeID=@Employee AND e.OriginalEmployeeId=@Employee
          AND a.ProgramOrCourse=e.Program AND a.GradeOrYearLevel=e.Grade
          AND NOT EXISTS (SELECT 1 FROM clauth.AppointmentOwnerEvent o WHERE o.AppointmentId=a.AppointmentID)
        """ + "\n";

    internal static bool Matches(Assignment assignment, EnrollmentFact fact) =>
        assignment.Year == new DateTime(fact.StartYear, 8, 1) && assignment.Department == fact.DepartmentCode &&
        (assignment.Program is null || assignment.Program == fact.ProgramCode) &&
        (assignment.Grade is null || assignment.Grade == fact.Grade);

    internal static DbString Id(string? id) => new() { IsAnsi = true, Length = 7, Value = id };
}

internal sealed class ErpScopeCredentials
{
    private readonly byte[] expected;

    public ErpScopeCredentials(IConfiguration configuration)
    {
        var secret = configuration["Phase5D:IncomingErpScopeSecret"];
        if (secret is not { Length: >= 32 and <= 256 })
            throw new InvalidOperationException("ERP scope workload credential required.");
        expected = SHA256.HashData(Encoding.UTF8.GetBytes("counsellink-erp-api:" + secret));
    }

    internal bool Verify(HttpRequest request)
    {
        if (request.Headers.Authorization.Count != 1 ||
            !AuthenticationHeaderValue.TryParse(request.Headers.Authorization[0], out var header) ||
            !header.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase) ||
            header.Parameter is not { Length: > 0 and <= 1024 } parameter)
            return false;
        try { return CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(Convert.FromBase64String(parameter))); }
        catch (FormatException) { return false; }
    }
}

internal static class ErpScopeEndpoint
{
    internal sealed record ScopeRequest(Guid RequestId, Guid Subject, Guid SessionId, string EmployeeId,
        string Purpose, DateOnly AsOf, string? StudentId, EnrollmentFact[] Candidates, string ActorAccessToken);

    internal static async Task<IResult> Handle(HttpContext context, ErpScopeCredentials credentials,
        AuthorityClient authority, CounselingScope scope, RequestAudit audit, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!credentials.Verify(context.Request)) return Results.StatusCode(401);
        var request = await context.Request.ReadFromJsonAsync<ScopeRequest>(ct);
        return await Read(context, request, authority, scope, audit, ct);
    }

    internal static async Task<IResult> Read(HttpContext context, ScopeRequest? request,
        AuthorityClient authority, CounselingScope scope, RequestAudit audit, CancellationToken ct)
    {
        if (request is null || request.RequestId == Guid.Empty || !AuthorityClient.ValidId(request.EmployeeId) ||
            request.StudentId is not null && !AuthorityClient.ValidId(request.StudentId) ||
            request.Purpose is not ("student_lookup" or "student_info" or "student_demography" or "student_family" or
                "student_parent" or "student_enrollment" or "college_timetable" or "bes_timetable") ||
            request.Candidates is not { Length: <= 100 } ||
            request.Candidates.Select(f => f.EnrollmentId).Distinct().Count() != request.Candidates.Length ||
            request.Candidates.Any(f => !AuthorityClient.ValidId(f.IdNumber) || f.EnrollmentId <= 0 ||
                request.StudentId is not null && f.IdNumber != request.StudentId))
            return Results.BadRequest();

        var actor = await authority.Authenticate(request.ActorAccessToken, AuthorityClient.ErpAudience, ct);
        if (actor is null || actor.Student || actor.Account != request.Subject || actor.Session != request.SessionId ||
            actor.Id != request.EmployeeId)
            return Results.StatusCode(401);

        var service = await authority.Facts(request.ActorAccessToken, "employee_service", actor.Id, ct);
        if (service is null || request.AsOf != service.AsOf)
            return Results.StatusCode(503);

        var approved = new List<int>();
        var year = CounselingScope.AcademicYear(service.AsOf);
        var eligible = CounselingScope.Active(service) && await scope.Roster(actor.Id, service.AsOf, ct);
        if (eligible)
        {
            var assignments = await scope.Assignments(actor.Id, service.AsOf, ct);
            var permission = request.Purpose switch
            {
                "student_demography" => "erp_demography",
                "student_family" or "student_parent" => "erp_family",
                "college_timetable" or "bes_timetable" => "erp_timetable",
                _ => null
            };
            foreach (var fact in request.Candidates)
            {
                if (fact.StartYear != year || fact.Status != "ENROLLED" || !assignments.Any(a => CounselingScope.Matches(a, fact)))
                    continue;
                if (permission is not null && (!await scope.HasGrant(actor.Account, permission, year, fact.DepartmentCode, ct) ||
                    !await scope.HasCurrentCase(actor.Id, fact.IdNumber, year, ct)))
                    continue;
                approved.Add(fact.EnrollmentId);
            }
            eligible = assignments.Any(a => a.Year.Year == year && a.Year.Month == 8 && a.Year.Day == 1);
            if (permission is not null && approved.Count == 0) eligible = false;
        }
        await audit.Write(context, "erp-scope", eligible ? "allowed" : "denied", actor);
        return Results.Ok(new { request.RequestId, Allowed = eligible, EnrollmentIds = approved.ToArray() });
    }
}
