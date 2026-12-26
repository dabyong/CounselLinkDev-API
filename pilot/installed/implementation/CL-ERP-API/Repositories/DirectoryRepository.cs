using CounselLink.Erp.Data;
using CounselLink.Erp.DTOs;

namespace CounselLink.Erp.Repositories;

public sealed class DirectoryRepository(ErpDatabase database)
{
    private const string EmployeePerson = """
        FROM directory.Employee AS e
        JOIN directory.Person AS p ON p.PersonID = e.PersonID
        WHERE e.EmployeeID = @IdNumber;
        """;

    internal Task<List<DepartmentOption>> DepartmentsAsync(CancellationToken ct)
        => database.QueryAsync<DepartmentOption>("""
            SELECT DepartmentID AS DepartmentId, DepartmentCode, DepartmentName
            FROM academic.Department
            ORDER BY DepartmentCode;
            """, null, ct);

    internal Task<List<ProgramLevelOption>> LevelsAsync(CancellationToken ct)
        => database.QueryAsync<ProgramLevelOption>("""
            SELECT ProgramLevelCode AS Level, LevelName
            FROM academic.ProgramLevel
            ORDER BY ProgramLevelCode;
            """, null, ct);

    internal Task<List<OfficeOption>> OfficesAsync(bool? active, CancellationToken ct)
        => database.QueryAsync<OfficeOption>("""
            SELECT OfficeID AS OfficeId, OfficeCode, OfficeName, IsActive
            FROM directory.Office
            WHERE @Active IS NULL OR IsActive = @Active
            ORDER BY OfficeCode;
            """, new { Active = active }, ct);

    internal Task<List<EmployeeSummary>> EmploymentAsync(string idNumber, DateOnly asOf, CancellationToken ct)
        => database.QueryAsync<EmployeeSummary>("""
            SELECT TOP (2) e.EmployeeID AS IdNumber,
              CONCAT_WS(N' ', p.FirstName, p.MiddleName, p.LastName, p.SuffixName) AS FullName,
              s.PositionTitle AS Position, o.OfficeCode, o.OfficeName, s.EmploymentStatus
            FROM directory.Employee AS e
            JOIN directory.Person AS p ON p.PersonID = e.PersonID
            JOIN directory.EmployeeServicePeriod AS s ON s.EmployeeID = e.EmployeeID
            JOIN directory.Office AS o ON o.OfficeID = s.OfficeID
            WHERE e.EmployeeID = @IdNumber AND s.EffectiveFrom <= @AsOf
              AND (s.EffectiveTo IS NULL OR @AsOf < s.EffectiveTo)
            ORDER BY s.EffectiveFrom;
            """, new { IdNumber = ErpDatabase.Identifier(idNumber, 7), AsOf = asOf.ToDateTime(TimeOnly.MinValue) }, ct);

    internal async Task<EmployeeBasicInfo?> EmployeeBasicAsync(string idNumber, CancellationToken ct)
        => (await database.QueryAsync<EmployeeBasicInfo>("""
            SELECT p.FirstName, p.MiddleName, p.LastName, p.SuffixName, p.GenderCode AS Gender,
                   p.BirthPlace AS PlaceOfBirth
            """ + "\n" + EmployeePerson, new { IdNumber = ErpDatabase.Identifier(idNumber, 7) }, ct)).SingleOrDefault();

    internal async Task<EmployeePersonalInfo?> EmployeePersonalAsync(string idNumber, CancellationToken ct)
        => (await database.QueryAsync<EmployeePersonalInfo>("""
            SELECT CONVERT(char(10), p.BirthDate, 23) AS DateOfBirth, p.Nationality, p.Religion,
                   p.Email AS EmailAdd, p.MobileNo, p.TelNo, p.HomeAddress AS PermanentAddress, p.CurrentAddress
            """ + "\n" + EmployeePerson, new { IdNumber = ErpDatabase.Identifier(idNumber, 7) }, ct)).SingleOrDefault();
}
