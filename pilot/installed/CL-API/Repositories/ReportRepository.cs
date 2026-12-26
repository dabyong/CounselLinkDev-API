using System.Data;
using CounselLink.API.Data;
using CounselLink.API.DTOs;
using Dapper;

namespace CounselLink.API.Repositories;

public sealed class ReportRepository : IReportRepository
{
    private readonly IDbConnectionFactory _factory;

    public ReportRepository(IDbConnectionFactory factory) => _factory = factory;

    public Task<IEnumerable<dynamic>> CompletedAppointmentsAsync(MonthlyReportFilterDto filter, int[] authorized)
        => MonthlyAsync(ScopedReportSql.Completed, filter, authorized);

    public Task<IEnumerable<dynamic>> ConcernFrequencyAsync(MonthlyReportFilterDto filter, int[] authorized)
        => MonthlyAsync(ScopedReportSql.Concerns, filter, authorized);

    public Task<IEnumerable<dynamic>> SessionModesAsync(MonthlyReportFilterDto filter, int[] authorized)
        => MonthlyAsync(ScopedReportSql.Modes, filter, authorized);

    public Task<IEnumerable<dynamic>> ExternalReferralsAsync(MonthlyReportFilterDto filter, int[] authorized)
        => MonthlyAsync(ScopedReportSql.Referrals, filter, authorized);

    public async Task<IEnumerable<dynamic>> MasterlistAsync(int[] authorized, string? employee)
    {
        using var connection = _factory.CreateConnection();
        return await connection.QueryAsync("""
            SELECT a.AppointmentID,a.IDNumber AS StudentID,a.GradeOrYearLevel,a.ProgramOrCourse,
                t.AppointmentType AS ModeOfCounseling,CAST(NULL AS varchar(100)) AS ReferredBy,
                CAST(NULL AS varchar(50)) AS ReferredTo,a.ReferralDate,
                CAST(NULL AS datetime) AS DateTimeOfCounseling,CAST(NULL AS varchar(50)) AS SessionType,
                CAST(NULL AS varchar(max)) AS AppointmentNotes,st.AppointmentStatus,at.AttendanceStatus
            FROM dbo.Appointment a LEFT JOIN dbo.CONST_AppointmentType t ON t.AppointmentTypeID=a.AppointmentTypeID
            JOIN dbo.CONST_AppointmentStatus st ON st.AppointmentStatusID=a.AppointmentStatusID
            JOIN dbo.CONST_AttendanceStatus at ON at.AttendanceStatusID=a.AttendanceStatusID
            WHERE a.AppointmentID IN @Authorized AND (@Employee IS NULL OR a.EmployeeID=@Employee) AND a.AppointmentStatusID IN (1,2,3,4)
            ORDER BY a.AppointmentDate DESC,a.AppointmentID DESC;
            """, new { Authorized = authorized, Employee = employee });
    }

    public async Task<AppointmentReportingSummary> SummaryAsync(AppointmentReportingFilterDto filter, int[] authorizedCaseIds)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@StartDate", filter.StartDate?.ToDateTime(TimeOnly.MinValue), DbType.Date);
        parameters.Add("@EndDate", filter.EndDate?.ToDateTime(TimeOnly.MinValue), DbType.Date);
        parameters.Add("@EmployeeID", filter.EmployeeID, DbType.AnsiString, size: 7);
        parameters.Add("@Authorized", authorizedCaseIds);
        using var result = await connection.QueryMultipleAsync("""
            SELECT a.AppointmentID,a.AppointmentTypeID,a.AppointmentStatusID,a.AttendanceStatusID
            INTO #ReportingAppointments
            FROM dbo.Appointment a
            WHERE a.AppointmentID IN @Authorized AND (@EmployeeID IS NULL OR a.EmployeeID=@EmployeeID) AND a.AppointmentStatusID NOT IN (5,6)
              AND (@StartDate IS NULL OR a.AppointmentDate>=@StartDate)
              AND (@EndDate IS NULL OR a.AppointmentDate<=@EndDate);

            SELECT COUNT(CASE WHEN AppointmentStatusID IN (1,2,3,4) THEN 1 END) AS TotalAppointments,
                   COUNT(CASE WHEN AppointmentStatusID=3 AND AttendanceStatusID=2 THEN 1 END) AS CompletedAppointments,
                   COUNT(CASE WHEN AppointmentStatusID=3 AND AttendanceStatusID=3 THEN 1 END) AS NoShows
            FROM #ReportingAppointments;

            SELECT a.AppointmentTypeID,t.AppointmentType AS ModeOfCounseling,COUNT(*) AS TotalCompletedSessions
            FROM #ReportingAppointments a JOIN dbo.CONST_AppointmentType t ON t.AppointmentTypeID=a.AppointmentTypeID
            WHERE a.AppointmentStatusID=3 AND a.AttendanceStatusID=2
            GROUP BY a.AppointmentTypeID,t.AppointmentType ORDER BY a.AppointmentTypeID;

            SELECT t.ConcernType,COUNT(DISTINCT ac.AppointmentConcernID) AS FrequencyCount
            FROM #ReportingAppointments a JOIN dbo.AppointmentConcern ac ON ac.AppointmentID=a.AppointmentID
            JOIN dbo.CONST_ConcernType t ON t.ConcernTypeID=ac.ConcernTypeID
            WHERE a.AppointmentStatusID=3 AND a.AttendanceStatusID=2
            GROUP BY t.ConcernType ORDER BY FrequencyCount DESC,t.ConcernType;

            SELECT AppointmentStatusID,AttendanceStatusID,COUNT(*) AS AppointmentCount FROM #ReportingAppointments
            WHERE NOT ((AppointmentStatusID IN (1,2,4) AND AttendanceStatusID=1)
                       OR (AppointmentStatusID=3 AND AttendanceStatusID IN (2,3)))
            GROUP BY AppointmentStatusID,AttendanceStatusID ORDER BY AppointmentStatusID,AttendanceStatusID;
            """, parameters);
        var totals = await result.ReadSingleAsync<AppointmentReportingTotals>();
        var modes = (await result.ReadAsync<AppointmentReportingMode>()).AsList();
        var concerns = (await result.ReadAsync<AppointmentReportingConcern>()).AsList();
        var unexpected = (await result.ReadAsync<AppointmentReportingStatusPair>()).AsList();
        return new AppointmentReportingSummary(totals, modes, concerns, unexpected);
    }

    private async Task<IEnumerable<dynamic>> MonthlyAsync(
        string query, MonthlyReportFilterDto filter, int[] authorized)
    {
        using var connection = _factory.CreateConnection();
        var parameters = new DynamicParameters();
        parameters.Add("@SchoolYearStart", filter.SchoolYearStart);
        parameters.Add("@ReportMonth", filter.ReportMonth);

        parameters.Add("@EmployeeID", filter.EmployeeID, DbType.AnsiString, size: 7);
        parameters.Add("@Authorized",authorized);

        return await connection.QueryAsync(
            query, parameters);
    }
}
