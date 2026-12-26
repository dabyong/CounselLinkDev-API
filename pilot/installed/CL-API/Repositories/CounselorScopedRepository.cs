using CounselLink.API.Data;
using Dapper;

namespace CounselLink.API.Repositories;

/// <summary>
/// Current case projections require the request’s authorized appointment set.
/// This repository does not authenticate users. The controller must supply the
/// EmployeeID taken from the validated portal identity (never from query/body).
/// </summary>
public sealed class CounselorScopedRepository : ICounselorScopedRepository
{
    private readonly IDbConnectionFactory _factory;

    public CounselorScopedRepository(IDbConnectionFactory factory) => _factory = factory;

    public async Task<IReadOnlyList<CounselorScopeAssignment>> GetAssignmentsAsync(
        string employeeId, DateTime schoolYear,DateOnly asOf)
    {
        using var connection = _factory.CreateConnection();
        var result = await connection.QueryAsync<CounselorScopeAssignment>(Authorization.DirectorAssignments.AtDay +
            """
            SELECT DISTINCT EmployeeId AS EmployeeID,Department AS DepartmentID,Program AS ProgramID,Grade AS YearOrGradeLevel,SchoolYear
            FROM LiveAssignments
            WHERE EmployeeId=@EmployeeID AND SchoolYear=@SchoolYear
            ORDER BY DepartmentID, YearOrGradeLevel
            """,
            new { EmployeeID=employeeId,SchoolYear=schoolYear.Date,Day=asOf.ToDateTime(TimeOnly.MinValue) });
        return result.ToList();
    }

    public Task<IEnumerable<dynamic>> GetAppointmentsAsync(
        string employeeId, DateTime schoolYear, int[] authorized, string? studentId)
        => QueryScopedAsync("""
            SELECT a.*,ac.ConcernTypeID
                FROM dbo.Appointment a
                OUTER APPLY (SELECT TOP(1) c.ConcernTypeID FROM dbo.AppointmentConcern c
                             WHERE c.AppointmentID=a.AppointmentID ORDER BY c.AppointmentConcernID) ac
                WHERE a.AppointmentID IN @Authorized AND a.EmployeeID=@EmployeeID
                  AND a.AppointmentDate>=@SchoolYear AND a.AppointmentDate<DATEADD(year,1,@SchoolYear)
                  AND a.AppointmentStatusID NOT IN (5,6)
                    AND (@SearchIDNumber IS NULL OR a.IDNumber=@SearchIDNumber)
                ORDER BY a.AppointmentDate DESC,a.AppointmentID DESC;
            """, employeeId, schoolYear, authorized, studentId);

    public Task<IEnumerable<dynamic>> GetSessionsAsync(
        string employeeId, DateTime schoolYear, int[] authorized)
        => QueryScopedAsync("""
            SELECT cs.*,CONVERT(TIME(0),cs.SessionStartTime) AS StartTime,
                       CONVERT(TIME(0),cs.SessionEndTime) AS EndTime
                FROM dbo.Appointment a
                JOIN dbo.CounselingSession cs ON cs.AppointmentID=a.AppointmentID AND cs.EmployeeID=a.EmployeeID AND cs.IDNumber=a.IDNumber
                WHERE a.AppointmentID IN @Authorized AND a.EmployeeID=@EmployeeID
                  AND a.AppointmentDate>=@SchoolYear AND a.AppointmentDate<DATEADD(year,1,@SchoolYear)
                  AND a.AppointmentStatusID NOT IN (5,6)
                ORDER BY cs.SessionDate DESC;
            """, employeeId, schoolYear, authorized);

    public Task<IEnumerable<dynamic>> GetAssessmentsAsync(
        string employeeId, DateTime schoolYear, int[] authorized)
        => QueryScopedAsync("""
            SELECT sa.*,cs.AppointmentID,cs.IDNumber
                FROM dbo.Appointment a
                JOIN dbo.CounselingSession cs ON cs.AppointmentID=a.AppointmentID AND cs.EmployeeID=a.EmployeeID AND cs.IDNumber=a.IDNumber
                JOIN dbo.StudentAssessment sa ON sa.SessionID=cs.SessionID
                WHERE a.AppointmentID IN @Authorized AND a.EmployeeID=@EmployeeID
                  AND a.AppointmentDate>=@SchoolYear AND a.AppointmentDate<DATEADD(year,1,@SchoolYear)
                  AND a.AppointmentStatusID NOT IN (5,6)
                ORDER BY sa.AssessmentID DESC;
            """, employeeId, schoolYear, authorized);

    public Task<IEnumerable<dynamic>> GetFollowUpsAsync(
        string employeeId, DateTime schoolYear, int[] authorized)
        => QueryScopedAsync("""
            SELECT sf.*,cs.IDNumber,cs.AppointmentID
                FROM dbo.Appointment a
                JOIN dbo.CounselingSession cs ON cs.AppointmentID=a.AppointmentID AND cs.EmployeeID=a.EmployeeID AND cs.IDNumber=a.IDNumber
                JOIN dbo.StudentAssessment sa ON sa.SessionID=cs.SessionID
                JOIN dbo.SessionFollowUp sf ON sf.AssessmentID=sa.AssessmentID
                  AND (sf.OriginalAppointmentID IS NULL OR sf.OriginalAppointmentID=a.AppointmentID)
                  AND NOT EXISTS(SELECT 1 FROM clauth.ManagedFollowUpResponsibility owner
                      WHERE owner.FollowUpId=sf.FollowUpId AND owner.CurrentOwner<>@EmployeeID)
                  AND (sf.FollowUpAppointmentID IS NULL OR EXISTS(SELECT 1 FROM dbo.Appointment linked
                      WHERE linked.AppointmentID=sf.FollowUpAppointmentID AND linked.IDNumber=a.IDNumber
                          AND linked.EmployeeID=a.EmployeeID))
                WHERE a.AppointmentID IN @Authorized AND a.EmployeeID=@EmployeeID
                  AND a.AppointmentDate>=@SchoolYear AND a.AppointmentDate<DATEADD(year,1,@SchoolYear)
                  AND a.AppointmentStatusID NOT IN (5,6)
                ORDER BY sf.TargetDate DESC;
            """, employeeId, schoolYear, authorized);

    public Task<IEnumerable<dynamic>> GetMasterlistAsync(
        string employeeId, DateTime schoolYear, int[] authorized)
        => QueryScopedAsync("""
            SELECT a.AppointmentID,a.IDNumber,a.GradeOrYearLevel,a.ProgramOrCourse,
                    a.AppointmentDate,a.StartTime,a.EndTime,a.AppointmentStatusID,
                    CAST(NULL AS int) AS SessionID,CAST(NULL AS datetime) AS SessionDate,
                    CAST(NULL AS varchar(max)) AS GeneralNotes,CAST(NULL AS int) AS AssessmentID,
                    CAST(NULL AS varchar(max)) AS ProgressNotes
                FROM dbo.Appointment a
                WHERE a.AppointmentID IN @Authorized AND a.EmployeeID=@EmployeeID
                  AND a.AppointmentDate>=@SchoolYear AND a.AppointmentDate<DATEADD(year,1,@SchoolYear)
                  AND a.AppointmentStatusID NOT IN (5,6)
                ORDER BY a.AppointmentDate DESC,a.AppointmentID DESC;
            """, employeeId, schoolYear, authorized);

    private async Task<IEnumerable<dynamic>> QueryScopedAsync(string query, string employeeId, DateTime schoolYear,
        int[] authorized, string? studentId = null)
    {
        using var connection = _factory.CreateConnection();
        return await connection.QueryAsync(query, new
        {
            EmployeeID = employeeId, SchoolYear = schoolYear.Date, Authorized = authorized, SearchIDNumber = studentId
        });
    }
}
