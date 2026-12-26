using CounselLink.Erp.Data;
using CounselLink.Erp.DTOs;
using CounselLink.Erp.Resource;
using Dapper;

namespace CounselLink.Erp.Repositories;

public sealed partial class StudentRepository(ErpDatabase database)
{
    private const string EnrollmentJoins = """
        FROM academic.Enrollment AS e
        JOIN academic.AcademicPeriod AS t ON t.PeriodID = e.PeriodID
        JOIN academic.SchoolYear AS y ON y.SchoolYearID = t.SchoolYearID
        JOIN academic.Program AS g ON g.ProgramID = e.ProgramID
        JOIN academic.Department AS d ON d.DepartmentID = g.DepartmentID
        LEFT JOIN academic.ClassSection AS c ON c.SectionID = e.SectionID
        """;

    private const string PersonJoins = """
        JOIN directory.Student AS s ON s.IDNumber = e.IDNumber
        JOIN directory.Person AS p ON p.PersonID = s.PersonID
        """;

    private const string PeriodFilter = """
        WHERE e.IDNumber = @IdNumber AND y.StartYear = @StartYear
          AND (@PeriodKind IS NULL OR t.PeriodKind = @PeriodKind
            OR (@IncludeAnnual = 1 AND t.PeriodKind = 'ANNUAL'))
          AND t.ProgramLevelCode IN @Levels
          AND (@Scoped = 0 OR e.EnrollmentID IN @EnrollmentIds)
        """;

    private const string EnrollmentOrder = "ORDER BY t.StartDate DESC, t.EndDate DESC, t.PeriodID, e.EnrollmentID";

    private const string LookupSql = """
        SELECT TOP (50) e.IDNumber,
               CONCAT_WS(N' ', p.FirstName, p.MiddleName, p.LastName, p.SuffixName) AS Name,
               g.ProgramName AS Program, d.DepartmentCode, d.DepartmentName,
               CONVERT(int, e.GradeOrYearLevel) AS YearOrGradeLevel, t.ProgramLevelCode AS Level,
               COUNT(*) OVER (PARTITION BY e.IDNumber) AS Matches
        """ + "\n" + EnrollmentJoins + "\n" + PersonJoins + """

        WHERE t.StartDate <= @AsOf AND @AsOf < t.EndDate
          AND t.ProgramLevelCode IN @Levels AND e.StatusCode = 'ENROLLED'
          AND e.EnrollmentID IN @EnrollmentIds
          AND (s.IDNumber = @Keyword COLLATE Latin1_General_100_BIN2
               OR CHARINDEX(@Keyword, CONCAT_WS(N' ', p.FirstName, p.MiddleName, p.LastName, p.SuffixName)) > 0
               OR CHARINDEX(@Keyword, CONCAT_WS(N' ', p.LastName, p.FirstName, p.MiddleName, p.SuffixName)) > 0)
        ORDER BY p.LastName, p.FirstName, e.IDNumber, t.PeriodID;
        """;

    private const string InfoColumns = """
        e.IDNumber, p.FirstName, p.MiddleName, p.LastName, p.SuffixName,
               g.ProgramName AS Course, g.ProgramCode AS CourseCode, d.DepartmentID AS DepartmentId,
               d.DepartmentCode, d.DepartmentName, CONVERT(int, e.GradeOrYearLevel) AS YearOrGradeLevel,
               c.SectionCode AS Section, t.ProgramLevelCode AS Level,
               CASE WHEN @Scoped = 0 THEN p.GenderCode END AS Gender,
               CASE WHEN @Scoped = 0 THEN p.MobileNo END AS ContactNo,
               CASE WHEN @Scoped = 0 THEN p.Email END AS Email,
               CASE WHEN @Scoped = 0 THEN p.HomeAddress END AS Address
        """;

    private const string InfoSql = "SELECT TOP (2) " + InfoColumns + "\n" +
        EnrollmentJoins + "\n" + PersonJoins + "\n" + PeriodFilter + "\n" + EnrollmentOrder;

    private const string DemographySql = """
        SELECT TOP (2) CONVERT(char(10), p.BirthDate, 23) AS DateOfBirth, p.BirthPlace AS PlaceOfBirth,
               p.GenderCode AS Gender, p.Nationality, p.Religion, p.TelNo, p.MobileNo,
               p.Email AS EmailAdd, p.HomeAddress, p.CurrentAddress
        """ + "\n" + EnrollmentJoins + "\n" + PersonJoins + "\n" + PeriodFilter + "\n" + EnrollmentOrder;

    private const string FamilySql = """
        SELECT COUNT(*) FROM directory.Student WHERE IDNumber = @IdNumber;

        SELECT p.FamilyPersonID AS MemberIdNumber, p.FullName, f.RelationshipCode AS RelDesc,
               p.LandlineNo, p.MobileNo AS CellphoneNo, f.IsPrimaryGuardian
        FROM directory.FamilyContact AS f
        JOIN directory.FamilyPerson AS p ON p.FamilyPersonID = f.FamilyPersonID
        WHERE f.IDNumber = @IdNumber
        ORDER BY f.IsPrimaryGuardian DESC, p.FamilyPersonID;
        """;

    private const string ParentSql = """
        SELECT p.FamilyPersonID AS ParentId, p.FullName, p.Occupation, p.LandlineNo, p.MobileNo AS CellphoneNo
        FROM directory.FamilyPerson AS p
        WHERE p.FamilyPersonID = @ParentId AND EXISTS (
            SELECT 1 FROM directory.FamilyContact AS f WHERE f.FamilyPersonID = p.FamilyPersonID
            AND f.IDNumber = @StudentId AND f.RelationshipCode IN ('PARENT', 'GUARDIAN')
        );
        """;

    private const string EnrollmentSql = """
        SELECT CONCAT('SYN-', y.StartYear, '-', y.StartYear + 1, '-', t.PeriodKind) AS SchoolYear,
               t.PeriodKind, t.ProgramLevelCode AS ProgramLevel, g.ProgramCode AS CourseCode,
               d.DepartmentCode, CONVERT(int, e.GradeOrYearLevel) AS YearOrGradeLevel, c.SectionCode AS Section,
               e.StatusCode AS EnrollmentStatus, e.EnrollmentTypeCode AS EnrollmentType,
               CONVERT(char(10), e.RecordedOn, 23) AS RecordedOn
        """ + "\n" + EnrollmentJoins + "\n" + PeriodFilter + "\n" + EnrollmentOrder;

    private const string EnrollmentKeySql = """
        SELECT TOP (2) e.EnrollmentID AS EnrollmentId, c.SectionCode AS Section, t.ProgramLevelCode AS Level
        """ + "\n" + EnrollmentJoins + "\n" + PeriodFilter + "\n" + EnrollmentOrder;

    private const string CollegeSubjectsSql = """
        SELECT o.ClassCode, s.SubjectCode, s.Title AS DescriptiveTitle,
               CASE m.WeekdayNumber WHEN 1 THEN 'Monday' WHEN 2 THEN 'Tuesday' WHEN 3 THEN 'Wednesday'
                 WHEN 4 THEN 'Thursday' WHEN 5 THEN 'Friday' WHEN 6 THEN 'Saturday' WHEN 7 THEN 'Sunday' END AS Day,
               CASE WHEN m.StartTime IS NOT NULL
                 THEN CONCAT(CONVERT(char(5), m.StartTime, 108), '-', CONVERT(char(5), m.EndTime, 108)) END AS Time,
               m.RoomCode AS Room, COALESCE(o.OfferedUnits, s.DefaultUnits) AS Units
        FROM academic.EnrolledSubject AS r
        JOIN academic.SubjectOffering AS o ON o.OfferingID = r.OfferingID
        JOIN academic.Subject AS s ON s.SubjectID = o.SubjectID
        LEFT JOIN academic.ClassMeeting AS m ON m.OfferingID = o.OfferingID
        WHERE r.EnrollmentID = @EnrollmentId
        ORDER BY o.ClassCode, m.WeekdayNumber, m.StartTime;
        """;

    internal static readonly string[] CollegeLevels = ["COLLEGE"];
    internal static readonly string[] BesLevels = ["ELEM", "JHS", "SHS"];
    internal static readonly string[] AllLevels = [.. CollegeLevels, .. BesLevels];

    internal sealed class LookupRow
    {
        public required string IdNumber { get; init; }
        public required string Name { get; init; }
        public required string Program { get; init; }
        public required string DepartmentCode { get; init; }
        public required string DepartmentName { get; init; }
        public int YearOrGradeLevel { get; init; }
        public required string Level { get; init; }
        public int Matches { get; init; }

        public LookupStudent ToDto() => new()
        {
            IdNumber = IdNumber, Name = Name, Program = Program, DepartmentCode = DepartmentCode,
            DepartmentName = DepartmentName, YearOrGradeLevel = YearOrGradeLevel, Level = Level
        };
    }

    internal sealed record EnrollmentKey(int EnrollmentId, string? Section, string Level);

    internal Task<List<LookupRow>> LookupAsync(string keyword, string[] levels, DateOnly asOf, int[] enrollmentIds, CancellationToken ct)
        => database.QueryAsync<LookupRow>(LookupSql,
            new { Keyword = keyword, Levels = levels, AsOf = asOf.ToDateTime(TimeOnly.MinValue), EnrollmentIds = enrollmentIds }, ct);

    internal Task<List<StudentInfo>> InfoAsync(string idNumber, AcademicSelector period, string[] levels, CancellationToken ct,
        int[]? enrollmentIds = null)
        => ReadEnrollmentAsync<StudentInfo>(InfoSql, idNumber, period, levels, ct, enrollmentIds);

    internal Task<List<StudentDemography>> DemographyAsync(string idNumber, AcademicSelector period, CancellationToken ct,
        int[]? enrollmentIds = null)
        => ReadEnrollmentAsync<StudentDemography>(DemographySql, idNumber, period, AllLevels, ct, enrollmentIds);

    internal Task<List<EnrollmentDetails>> EnrollmentAsync(string idNumber, AcademicSelector period, CancellationToken ct,
        int[]? enrollmentIds = null)
        => ReadEnrollmentAsync<EnrollmentDetails>(EnrollmentSql, idNumber, period, AllLevels, ct, enrollmentIds);

    internal Task<List<EnrollmentKey>> ResolveEnrollmentAsync(string idNumber, AcademicSelector period, string[] levels,
        CancellationToken ct, int[]? enrollmentIds = null)
        => ReadEnrollmentAsync<EnrollmentKey>(EnrollmentKeySql, idNumber, period, levels, ct, enrollmentIds);

    internal Task<List<EnrollmentFact>> ScopeFactsAsync(string? id, AcademicSelector? period, string[] levels,
        DateOnly asOf, CancellationToken ct) => database.QueryAsync<EnrollmentFact>("""
            SELECT TOP (101) e.EnrollmentID AS EnrollmentId,e.IDNumber,CONVERT(int,y.StartYear) AS StartYear,
                   t.PeriodKind,t.ProgramLevelCode AS Level,d.DepartmentCode,g.ProgramCode,
                   CONVERT(int,e.GradeOrYearLevel) AS Grade,c.SectionCode AS Section,e.StatusCode AS Status
            """ + "\n" + EnrollmentJoins + "\n" + """
            WHERE (@Id IS NULL OR e.IDNumber=@Id) AND t.ProgramLevelCode IN @Levels
              AND ((@StartYear IS NULL AND t.StartDate<=@AsOf AND @AsOf<t.EndDate AND e.StatusCode='ENROLLED')
                OR (y.StartYear=@StartYear AND (@PeriodKind IS NULL OR t.PeriodKind=@PeriodKind
                    OR (@IncludeAnnual=1 AND t.PeriodKind='ANNUAL'))))
            ORDER BY e.EnrollmentID;
            """, new
            {
                Id = id, Levels = levels, AsOf = asOf.ToDateTime(TimeOnly.MinValue),
                StartYear = period?.StartYear, PeriodKind = period?.PeriodKind, IncludeAnnual = period?.IncludeAnnual ?? false
            }, ct);

    public Task<List<CollegeSubject>> CollegeSubjectsAsync(int enrollmentId, CancellationToken ct)
        => database.QueryAsync<CollegeSubject>(CollegeSubjectsSql, new { EnrollmentId = enrollmentId }, ct);

    public Task<List<FamilyContact>?> FamilyAsync(string idNumber, CancellationToken ct)
        => ReadStudentCollectionAsync<FamilyContact>(FamilySql, idNumber, ct);

    public async Task<ParentDetails?> ParentAsync(string studentId, string parentId, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        return await connection.QuerySingleOrDefaultAsync<ParentDetails>(new CommandDefinition(ParentSql,
            new { ParentId = ErpDatabase.Identifier(parentId, 12), StudentId = ErpDatabase.Identifier(studentId, 7) }, cancellationToken: ct));
    }

    private Task<List<T>> ReadEnrollmentAsync<T>(string sql, string idNumber, AcademicSelector period, string[] levels,
        CancellationToken ct, int[]? enrollmentIds = null)
        => database.QueryAsync<T>(sql, new
        {
            IdNumber = ErpDatabase.Identifier(idNumber, 7), period.StartYear, period.PeriodKind, period.IncludeAnnual,
            Levels = levels, Scoped = enrollmentIds is not null, EnrollmentIds = enrollmentIds ?? []
        }, ct);

    private async Task<List<T>?> ReadStudentCollectionAsync<T>(string sql, string idNumber, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        await using var result = await connection.QueryMultipleAsync(new CommandDefinition(sql,
            new { IdNumber = ErpDatabase.Identifier(idNumber, 7) }, cancellationToken: ct));
        return await result.ReadSingleAsync<int>() == 0 ? null : (await result.ReadAsync<T>()).AsList();
    }
}
