namespace CounselLink.API.Repositories;

internal static class ScopedReportSql
{

    internal const string Completed = """
        SET NOCOUNT ON;
        
            IF @ReportMonth IS NOT NULL
               AND (@ReportMonth < 1 OR @ReportMonth > 12)
                THROW 50001, 'Invalid ReportMonth.', 1;
        
            DECLARE @StartDate DATE, @EndDate DATE;
        
            IF @ReportMonth IS NOT NULL
            BEGIN
                DECLARE @TargetYear INT =
                    CASE
                        WHEN @ReportMonth >= 8
                        THEN @SchoolYearStart
                        ELSE @SchoolYearStart + 1
                    END;
        
                SET @StartDate =
                    DATEFROMPARTS(@TargetYear, @ReportMonth, 1);
        
                SET @EndDate =
                    DATEADD(MONTH, 1, @StartDate);
            END
            ELSE
            BEGIN
                SET @StartDate =
                    DATEFROMPARTS(@SchoolYearStart, 8, 1);
        
                SET @EndDate =
                    DATEFROMPARTS(@SchoolYearStart + 1, 8, 1);
            END;
        
            SELECT
                YEAR(a.AppointmentDate) AS ReportYear,
                MONTH(a.AppointmentDate) AS ReportMonthNumber,
                DATENAME(MONTH, a.AppointmentDate) AS ReportMonthName,
                ca.DepartmentID,
                c.EmployeeID,
                CONCAT(c.FirstName, ' ', c.LastName) AS CounselorName,
                COUNT(DISTINCT a.AppointmentID)
                    AS TotalCompletedAppointments
            FROM dbo.Appointment a
            LEFT JOIN dbo.Counselor c
                ON c.EmployeeID = a.EmployeeID
            OUTER APPLY
            (
                SELECT TOP 1 ca_sub.DepartmentID
                FROM dbo.CounselorAssignment ca_sub
                WHERE ca_sub.EmployeeID = c.EmployeeID
                  AND (
                      ca_sub.SchoolYear IS NULL
                      OR YEAR(ca_sub.SchoolYear) = @SchoolYearStart
                  )
                ORDER BY ca_sub.AssignmentID DESC
            ) ca
            WHERE a.AppointmentID IN @Authorized
              AND a.AppointmentDate >= @StartDate
              AND a.AppointmentDate < @EndDate
              AND a.AppointmentStatusID = 3 AND a.AttendanceStatusID = 2
              AND (
                  @EmployeeID IS NULL
                  OR a.EmployeeID = @EmployeeID
              )
            GROUP BY
                YEAR(a.AppointmentDate),
                MONTH(a.AppointmentDate),
                DATENAME(MONTH, a.AppointmentDate),
                ca.DepartmentID,
                c.EmployeeID,
                c.FirstName,
                c.LastName
            ORDER BY
                ReportYear,
                ReportMonthNumber,
                ca.DepartmentID,
                CounselorName;
        """;

    internal const string Concerns = """
        SET NOCOUNT ON;
        
            IF @ReportMonth IS NOT NULL AND (@ReportMonth < 1 OR @ReportMonth > 12)
                THROW 50001, 'Invalid ReportMonth. Month must be between 1 and 12.', 1;
        
            DECLARE @StartDate DATE, @EndDate DATE;
            IF @ReportMonth IS NOT NULL
            BEGIN
                DECLARE @TargetYear INT = CASE WHEN @ReportMonth >= 8 THEN @SchoolYearStart ELSE @SchoolYearStart + 1 END;
                SET @StartDate = DATEFROMPARTS(@TargetYear, @ReportMonth, 1);
                SET @EndDate   = DATEADD(MONTH, 1, @StartDate);
            END
            ELSE
            BEGIN
                SET @StartDate = DATEFROMPARTS(@SchoolYearStart, 8, 1);
                SET @EndDate   = DATEFROMPARTS(@SchoolYearStart + 1, 8, 1);
            END;
        
            SELECT
                YEAR(a.AppointmentDate) AS ReportYear,
                MONTH(a.AppointmentDate) AS ReportMonthNumber,
                DATENAME(MONTH, a.AppointmentDate) AS ReportMonthName,
                ct.ConcernType,
                COUNT(DISTINCT ac.AppointmentConcernID) AS FrequencyCount
            FROM AppointmentConcern ac
            JOIN CONST_ConcernType ct ON ct.ConcernTypeID = ac.ConcernTypeID
            JOIN Appointment a ON a.AppointmentID = ac.AppointmentID
            WHERE a.AppointmentID IN @Authorized
              AND a.AppointmentDate >= @StartDate
              AND a.AppointmentDate < @EndDate
              AND a.AppointmentStatusID = 3 AND a.AttendanceStatusID = 2
              AND (@EmployeeID IS NULL OR a.EmployeeID = @EmployeeID)
            GROUP BY YEAR(a.AppointmentDate), MONTH(a.AppointmentDate), DATENAME(MONTH, a.AppointmentDate), ct.ConcernType
            ORDER BY ReportYear, ReportMonthNumber, FrequencyCount DESC;
        """;

    internal const string Modes = """
        SET NOCOUNT ON;
        
            IF @ReportMonth IS NOT NULL
               AND (@ReportMonth < 1 OR @ReportMonth > 12)
                THROW 50001, 'Invalid ReportMonth.', 1;
        
            DECLARE @StartDate DATE, @EndDate DATE;
        
            IF @ReportMonth IS NOT NULL
            BEGIN
                DECLARE @TargetYear INT =
                    CASE
                        WHEN @ReportMonth >= 8
                        THEN @SchoolYearStart
                        ELSE @SchoolYearStart + 1
                    END;
        
                SET @StartDate =
                    DATEFROMPARTS(@TargetYear, @ReportMonth, 1);
        
                SET @EndDate =
                    DATEADD(MONTH, 1, @StartDate);
            END
            ELSE
            BEGIN
                SET @StartDate =
                    DATEFROMPARTS(@SchoolYearStart, 8, 1);
        
                SET @EndDate =
                    DATEFROMPARTS(@SchoolYearStart + 1, 8, 1);
            END;
        
            SELECT
                YEAR(a.AppointmentDate) AS ReportYear,
                MONTH(a.AppointmentDate) AS ReportMonthNumber,
                DATENAME(MONTH, a.AppointmentDate) AS ReportMonthName,
                t.AppointmentType AS ModeOfCounseling,
                COUNT(*) AS TotalCompletedSessions
            FROM dbo.Appointment a
            JOIN dbo.CONST_AppointmentType t
                ON t.AppointmentTypeID = a.AppointmentTypeID
            WHERE a.AppointmentID IN @Authorized
              AND a.AppointmentDate >= @StartDate
              AND a.AppointmentDate < @EndDate
              AND a.AppointmentStatusID = 3 AND a.AttendanceStatusID = 2
              AND (@EmployeeID IS NULL OR a.EmployeeID = @EmployeeID)
            GROUP BY
                YEAR(a.AppointmentDate),
                MONTH(a.AppointmentDate),
                DATENAME(MONTH, a.AppointmentDate),
                t.AppointmentType
            ORDER BY
                ReportYear,
                ReportMonthNumber,
                TotalCompletedSessions DESC;
        """;

    internal const string Referrals = """
        SET NOCOUNT ON;
        
            IF @ReportMonth IS NOT NULL AND (@ReportMonth < 1 OR @ReportMonth > 12)
                THROW 50001, 'Invalid ReportMonth. Month must be between 1 and 12.', 1;
        
            DECLARE @StartDate DATE, @EndDate DATE;
            IF @ReportMonth IS NOT NULL
            BEGIN
                DECLARE @TargetYear INT = CASE WHEN @ReportMonth >= 8 THEN @SchoolYearStart ELSE @SchoolYearStart + 1 END;
                SET @StartDate = DATEFROMPARTS(@TargetYear, @ReportMonth, 1);
                SET @EndDate   = DATEADD(MONTH, 1, @StartDate);
            END
            ELSE
            BEGIN
                SET @StartDate = DATEFROMPARTS(@SchoolYearStart, 8, 1);
                SET @EndDate   = DATEFROMPARTS(@SchoolYearStart + 1, 8, 1);
            END;
        
            SELECT
                YEAR(a.AppointmentDate) AS ReportYear,
                MONTH(a.AppointmentDate) AS ReportMonthNumber,
                DATENAME(MONTH, a.AppointmentDate) AS ReportMonthName,
                a.AppointmentID,
                a.AppointmentDate,
                CAST(NULL AS varchar(7)) AS IDNumber,
                CAST(NULL AS varchar(100)) AS ReferredBy,
                a.ReferralDate,
                c.EmployeeID,
                CONCAT(c.FirstName, ' ', c.LastName) AS CounselorName
            FROM Appointment a
            JOIN Counselor c ON c.EmployeeID = a.EmployeeID
            WHERE a.AppointmentID IN @Authorized
              AND a.AppointmentDate >= @StartDate
              AND a.AppointmentDate < @EndDate
              AND a.AppointmentTypeID = 4 -- Referred
              AND a.AppointmentStatusID IN (1,2,3,4)
              AND (@EmployeeID IS NULL OR a.EmployeeID = @EmployeeID)
            ORDER BY ReportYear, ReportMonthNumber, a.AppointmentDate, a.AppointmentTime;
        """;

}
