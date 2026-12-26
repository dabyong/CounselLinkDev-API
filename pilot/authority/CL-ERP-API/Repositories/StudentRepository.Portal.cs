using CounselLink.Erp.Data;
using CounselLink.Erp.DTOs;

namespace CounselLink.Erp.Repositories;

public sealed partial class StudentRepository
{
    private const string PortalInfoSql = "SELECT TOP (2) " + InfoColumns + """
        , CONVERT(int, y.StartYear) AS StartYear, t.PeriodKind, e.ProgramID AS ProgramId,
          e.StatusCode AS EnrollmentStatus, e.EnrollmentTypeCode AS EnrollmentType
        """ + "\n" + EnrollmentJoins + "\n" + PersonJoins + "\n" + PeriodFilter + "\n" + EnrollmentOrder;

    private const string PortalHistorySql = """
        SELECT COUNT(*) FROM directory.Student WHERE IDNumber = @IdNumber;

        SELECT CONVERT(int, y.StartYear) AS StartYear, t.PeriodKind, t.ProgramLevelCode AS Level,
               g.ProgramCode AS CourseCode, d.DepartmentCode, CONVERT(int, e.GradeOrYearLevel) AS YearOrGradeLevel,
               c.SectionCode AS Section, e.StatusCode AS Status
        """ + "\n" + EnrollmentJoins + """

        WHERE e.IDNumber = @IdNumber
        ORDER BY t.StartDate, t.EndDate, t.PeriodID, e.EnrollmentID;
        """;

    private const string PortalPersonSql = """
        SELECT s.IDNumber, p.FirstName, p.MiddleName, p.LastName, p.SuffixName, p.GenderCode AS Gender,
               CONVERT(char(10), p.BirthDate, 23) AS DateOfBirth
        FROM directory.Student AS s
        JOIN directory.Person AS p ON p.PersonID = s.PersonID
        WHERE s.IDNumber = @IdNumber;
        """;

    private const string EducationSql = """
        SELECT COUNT(*) FROM directory.Student WHERE IDNumber = @IdNumber;

        SELECT LevelDescription AS ProgramName, SchoolName, CONVERT(int, CompletionYear) AS YearGraduated
        FROM directory.EducationHistory
        WHERE IDNumber = @IdNumber
        ORDER BY EntryNumber;
        """;

    internal Task<List<PortalStudentInfo>> PortalInfoAsync(string idNumber, AcademicSelector period, CancellationToken ct)
        => ReadEnrollmentAsync<PortalStudentInfo>(PortalInfoSql, idNumber, period, AllLevels, ct);

    internal Task<List<PortalEnrollment>?> PortalHistoryAsync(string idNumber, CancellationToken ct)
        => ReadStudentCollectionAsync<PortalEnrollment>(PortalHistorySql, idNumber, ct);

    internal async Task<PortalPerson?> PortalPersonAsync(string idNumber, CancellationToken ct)
        => (await database.QueryAsync<PortalPerson>(PortalPersonSql,
            new { IdNumber = ErpDatabase.Identifier(idNumber, 7) }, ct)).SingleOrDefault();

    internal Task<List<PriorEducation>?> EducationAsync(string idNumber, CancellationToken ct)
        => ReadStudentCollectionAsync<PriorEducation>(EducationSql, idNumber, ct);

    internal Task<List<EnrollmentKey>> ResolvePortalEnrollmentAsync(string idNumber, AcademicSelector period, CancellationToken ct)
        => ResolveEnrollmentAsync(idNumber, period, AllLevels, ct);
}
