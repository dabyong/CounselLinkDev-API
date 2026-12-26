using System.Data;
using Dapper;

namespace CounselLink.API.Authorization;

internal sealed record DirectorCommand(Guid RequestId,string Operation,string EmployeeId,int Year,string Department,
    DateOnly From,DateOnly? To,string Reason, string? Program=null,int? Grade=null,long? Id=null,
    string? ExpectedVersion=null,string? Destination=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Guid? HandoffId=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DateTimeOffset? HandoffExpiresUtc=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    HandoffItem[]? HandoffItems=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ScheduleChange? Schedule=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Guid? TransferProposalId=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? TargetDepartment=null);
internal sealed record EligibilityRow(long Id,string EmployeeId,string State,DateTime EffectiveFrom,DateTime? EffectiveTo,
    byte[] Version,string Provenance);
internal sealed record ResponsibilityRow(long Id,string EmployeeId,string Department,string? Program,int? Grade,
    DateTime SchoolYear,DateTime EffectiveFrom,DateTime EffectiveTo,byte[] Version);
internal sealed record CoverageRow(long Id,long ResponsibilityId,string SubstituteId,DateTime EffectiveFrom,DateTime EffectiveTo,byte[] Version);
internal sealed record DirectorPreview(Guid PreviewId,Guid AccountId,Guid SessionId,Guid RequestId,string Operation,
    string Target,byte[] Digest,string CommandJson);
internal sealed record DirectorReceipt(byte[] Digest,string ResultJson);
internal sealed record DirectorResult(Guid RequestId,long? AffectedId);
internal sealed record CoverageProjection(long Id,string EmployeeId,string? Program,int? Grade,string? Provider,bool IsReplacement);

internal sealed class ManagementFailure(int status,string code) : Exception(code)
{
    internal int Status { get; }=status;
    internal string Code { get; }=code;
}

internal sealed record DirectorCalendar(int Year)
{
    internal DateTime Start => new(Year,8,1);
    internal DateTime End => Start.AddYears(1);
}

internal sealed partial class ManagementStore(IDbConnection db,IDbTransaction tx,CancellationToken ct,DirectorCalendar calendar)
{
    internal const string ScopeLockSql="""
        DECLARE @status int;
        EXEC @status=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
            @LockMode=@Mode,@LockOwner='Transaction',@LockTimeout=8000;
        IF @status<0 THROW 56420,'Effective scope unavailable.',1;
        """;
    internal int Year => calendar.Year;
    internal static readonly string[] Departments=["SHAS","SACE","SECAP","SABH","BES"];
    internal DateTime Start => calendar.Start;
    internal DateTime End => calendar.End;

    internal static DateTime Day(DateOnly date) => date.ToDateTime(TimeOnly.MinValue);
    internal Task Execute(string sql,object? args=null) => db.ExecuteAsync(new CommandDefinition(sql,args,tx,10,cancellationToken:ct));
    internal Task<T?> One<T>(string sql,object? args=null) =>
        db.QuerySingleOrDefaultAsync<T>(new CommandDefinition(sql,args,tx,10,cancellationToken:ct));
    internal Task<IEnumerable<T>> Many<T>(string sql,object? args=null) =>
        db.QueryAsync<T>(new CommandDefinition(sql,args,tx,10,cancellationToken:ct));

    internal async Task Grants(Guid account,string capability,int year,IEnumerable<string> needed)
    {
        var granted=await GrantDepartments(account,capability,year);
        if (needed.Except(granted,StringComparer.Ordinal).Any()) throw new ManagementFailure(403,"operation_forbidden");
    }

    internal async Task<bool> HasGrant(Guid account,string capability,int year,string department) =>
        (await GrantDepartments(account,capability,year)).Contains(department,StringComparer.Ordinal);

    // Opt in only on approved Director endpoints. Legacy commands retain their own checks.
    internal bool IsDirectorRevision { get; init; }
    internal bool Schoolwide { get; set; }
    private Task<IEnumerable<string>> GrantDepartments(Guid account,string capability,int year) =>
        Schoolwide ? Many<string>("""
            SELECT DepartmentCode FROM clauth.DirectorScope(@account)
            WHERE Capability=@capability AND SchoolYearStart=@year;
            """,new { account,capability,year }) :
        Many<string>("""
            SELECT g.DepartmentCode FROM clauth.PermissionGrant g WITH(HOLDLOCK)
              JOIN clauth.DirectorGrantExpiry e WITH(HOLDLOCK) ON e.GrantId=g.GrantId
            WHERE g.AccountId=@account AND g.Capability=@capability AND g.SchoolYearStart=@year
              AND g.GrantedUtc<=SYSUTCDATETIME() AND g.RevokedUtc IS NULL AND e.ExpiresUtc>SYSUTCDATETIME();
            """,new { account,capability,year });

    internal async Task<string[]> EmployeeScopes(string employee,DateTime day)
    {
        var assignments=(await Many<string>("""
            SELECT DISTINCT Department FROM clauth.ResponsibilityPeriod WITH(HOLDLOCK)
            WHERE EmployeeId=@employee AND SchoolYear=@Start AND EffectiveTo>@day AND EffectiveFrom<EffectiveTo;
            """,new { employee,Start,day })).ToArray();
        var anchor=(await Many<string>("""
            SELECT d.Department FROM clauth.RosterScopeAnchor a WITH(HOLDLOCK)
            JOIN clauth.RosterAnchorDepartment d WITH(HOLDLOCK) ON d.EmployeeId=a.EmployeeId
            WHERE a.EmployeeId=@employee AND a.OfficeCode='GUIDANCE' AND a.EffectiveFrom=@Start AND a.EffectiveTo=@End
              AND a.EffectiveFrom<=@day AND a.EffectiveTo>@day;
            """,new { employee,Start,End,day })).ToArray();
        if (anchor.Length>0)
        {
            if (Departments.Except(anchor,StringComparer.Ordinal).Any() || anchor.Length!=Departments.Length)
                throw new InvalidDataException("Pilot scope anchor differs.");
            return anchor;
        }
        return assignments;
    }

    internal Task<EligibilityRow?> Eligibility(string employee,DateTime day) => One<EligibilityRow>("""
        SELECT Id,EmployeeId,State,EffectiveFrom,EffectiveTo,Version,Provenance FROM clauth.EligibilityPeriod WITH(HOLDLOCK)
        WHERE EmployeeId=@employee AND EffectiveFrom<=@day AND (EffectiveTo IS NULL OR EffectiveTo>@day);
        """,new { employee,day });

    internal Task<ResponsibilityRow?> Responsibility(long id) => One<ResponsibilityRow>("""
        SELECT Id,EmployeeId,Department,Program,Grade,SchoolYear,EffectiveFrom,EffectiveTo,Version
        FROM clauth.ResponsibilityPeriod WITH(HOLDLOCK) WHERE Id=@id;
        """,new { id });

    internal Task<CoverageRow?> Coverage(long id) => One<CoverageRow>("""
        SELECT Id,ResponsibilityId,SubstituteId,EffectiveFrom,EffectiveTo,Version
        FROM clauth.CoveragePeriod WITH(HOLDLOCK) WHERE Id=@id;
        """,new { id });

    internal Task<DirectorReceipt?> Receipt(Guid account,Guid request) => One<DirectorReceipt>("""
        SELECT Digest,ResultJson FROM clauth.DirectorCommandReceipt WITH(HOLDLOCK)
        WHERE AccountId=@account AND RequestId=@request;
        """,new { account,request });

    internal Task<DirectorPreview?> Preview(Guid preview,Guid account,Guid session) => One<DirectorPreview>("""
        SELECT PreviewId,AccountId,SessionId,RequestId,Operation,Target,Digest,CommandJson
        FROM clauth.DirectorPreview WHERE PreviewId=@preview AND AccountId=@account AND SessionId=@session
          AND ExpiresUtc>SYSUTCDATETIME();
        """,new { preview,account,session });

    internal async Task EnsureClear(string employee,DateTime from)
    {
        // An unresolved legacy appointment can lack a verified exact enrollment link.
        // Its owner is known, so any reduction of that owner's responsibility fails closed.
        var count=await One<int>("""
            SELECT CASE WHEN EXISTS(
                SELECT 1 FROM dbo.Appointment WITH(HOLDLOCK) WHERE EmployeeId=@employee
                  AND AppointmentStatusId IN (1,2,3) AND AttendanceStatusId=1
            ) OR EXISTS(
                SELECT 1 FROM dbo.Appointment a JOIN dbo.AppointmentRescheduleHistory h ON h.AppointmentId=a.AppointmentId
                WHERE a.EmployeeId=@employee AND h.ProposalStatus='Pending'
            ) OR EXISTS(
                SELECT 1 FROM dbo.CounselingSession s JOIN dbo.StudentAssessment a ON a.SessionId=s.SessionId
                LEFT JOIN dbo.SessionFollowUp f ON f.AssessmentId=a.AssessmentId
                LEFT JOIN clauth.CaseResponsibility r ON r.CaseId=s.AppointmentID
                LEFT JOIN clauth.ManagedFollowUpResponsibility m ON m.FollowUpId=f.FollowUpID
                WHERE (COALESCE(r.CurrentOwner,s.EmployeeId)=@employee AND (a.IsForMonitoring=1 OR a.IsFollowUpNeeded=1))
                   OR (COALESCE(m.CurrentOwner,s.EmployeeId)=@employee AND f.FollowUpStatus='Pending')
            ) THEN 1 ELSE 0 END;
            """,new { employee });
        if (count!=0) throw new ManagementFailure(409,"unresolved_work");
    }

    internal async Task NoDependentCoverage(long responsibility,DateTime end)
    {
        if (await One<int>("""
            SELECT COUNT(*) FROM clauth.CoveragePeriod WITH(HOLDLOCK)
            WHERE ResponsibilityId=@responsibility AND EffectiveFrom<EffectiveTo AND EffectiveTo>@end;
            """,new { responsibility,end })!=0)
            throw new ManagementFailure(409,"coverage_active");
    }

    internal async Task NoPrimaryOverlap(DirectorCommand c,long? excluding)
    {
        if (await One<int>("""
            SELECT COUNT(*) FROM clauth.ResponsibilityPeriod WITH(HOLDLOCK)
            WHERE SchoolYear=@Start AND Department=@Department AND (@excluding IS NULL OR Id<>@excluding)
              AND (Program=@Program OR Program IS NULL AND @Program IS NULL)
              AND (Grade=@Grade OR Grade IS NULL AND @Grade IS NULL)
              AND EffectiveFrom<@Until AND EffectiveTo>@Beginning AND EffectiveFrom<EffectiveTo;
            """,new { Start,c.Department,c.Program,c.Grade,excluding,Beginning=Day(c.From),Until=Day(c.To!.Value) })!=0)
            throw new ManagementFailure(409,"overlapping_primary");
    }

    internal async Task NoCoverageOverlap(long source,DateTime from,DateTime to,string primary,string substitute,long? excluding)
    {
        if (await One<int>("""
            SELECT COUNT(*) FROM clauth.CoveragePeriod c WITH(HOLDLOCK)
            JOIN clauth.ResponsibilityPeriod r ON r.Id=c.ResponsibilityId
            WHERE c.EffectiveFrom<@to AND c.EffectiveTo>@from AND c.EffectiveFrom<c.EffectiveTo
              AND (@excluding IS NULL OR c.Id<>@excluding)
              AND (c.ResponsibilityId=@source OR c.SubstituteId=@primary OR r.EmployeeId=@substitute);
            """,new { source,from,to,primary,substitute,excluding })!=0)
            throw new ManagementFailure(409,"overlapping_coverage");
    }

    internal async Task<IEnumerable<CoverageProjection>> CoverageAt(string department,string? program,int? grade,DateTime day) =>
        await Many<CoverageProjection>("""
            SELECT r.Id,r.EmployeeId,r.Program,r.Grade,s.EmployeeId AS Provider,CONVERT(bit,COALESCE(s.IsReplacement,0)) AS IsReplacement
            FROM clauth.ResponsibilityPeriod r
            LEFT JOIN clauth.EffectiveCounselorScope(@day) s ON s.Id=r.Id AND s.CanBook=1
            WHERE r.Department=@department AND r.SchoolYear=@Start AND r.EffectiveFrom<=@day AND r.EffectiveTo>@day
              AND (r.Program IS NULL OR r.Program=@program) AND (r.Grade IS NULL OR r.Grade=@grade)
            ORDER BY CASE WHEN r.Program IS NULL THEN 0 ELSE 2 END + CASE WHEN r.Grade IS NULL THEN 0 ELSE 1 END DESC;
            """,new { department,program,grade,day,Start });

    internal static void Expect(byte[] version,string? expected)
    {
        if (!string.Equals(Convert.ToHexString(version),expected,StringComparison.Ordinal))
            throw new ManagementFailure(409,"version_conflict");
    }
}
