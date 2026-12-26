CREATE PROCEDURE clauth.ReadDirectorDashboardReport
    @Account uniqueidentifier,@StartDate date,@EndDate date,@Department varchar(10),@Employee varchar(7),
    @Program varchar(50),@Gender varchar(20),@Reason nvarchar(120),@Type int,@Concern int,
    @Status int,@Attendance int,@Grade int,@Section varchar(32)
AS
BEGIN
    SET NOCOUNT ON;
    IF @StartDate IS NULL OR @EndDate IS NULL OR DATEDIFF(day,@StartDate,@EndDate) NOT BETWEEN 0 AND 365
        THROW 56609,'Invalid reporting interval.',1;
    DECLARE @Through date=DATEADD(day,1,@EndDate),@Now datetime2(7)=SYSUTCDATETIME();
    SELECT DISTINCT y.StartDate AS SchoolYear,g.DepartmentCode
      INTO #Authorized
    FROM clauth.PermissionGrant g JOIN clauth.DirectorGrantExpiry x ON x.GrantId=g.GrantId
    JOIN academic.SchoolYear y ON y.StartYear=g.SchoolYearStart
    WHERE g.AccountId=@Account AND g.Capability='director_aggregate' AND g.GrantedUtc<=@Now AND g.RevokedUtc IS NULL
      AND x.ExpiresUtc>@Now AND y.StartDate<@Through AND y.EndDate>@StartDate
      AND (@Department IS NULL OR g.DepartmentCode=@Department);
    IF NOT EXISTS(SELECT 1 FROM #Authorized) THROW 56602,'Reporting scope is unavailable.',1;

    IF @Employee IS NOT NULL AND NOT EXISTS
    (
        SELECT 1 FROM clauth.EffectiveCounselorScope(CONVERT(date,DATEADD(hour,8,@Now))) s
        JOIN #Authorized permitted ON permitted.SchoolYear=s.SchoolYear
            AND permitted.DepartmentCode=s.Department COLLATE Latin1_General_100_BIN2
        WHERE s.EmployeeId=@Employee
    ) THROW 56602,'Counselor is outside the authorized roster.',1;

    SELECT a.AppointmentID,a.AppointmentDate,a.AppointmentTypeID,a.AppointmentStatusID,a.AttendanceStatusID,
           a.IDNumber,p.GenderCode,e.HistoricalCounselingDepartment,concern.ConcernTypeID
      INTO #Appointments
    FROM dbo.Appointment a
    JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=a.AppointmentID
      AND e.StudentId=a.IDNumber AND e.Program=a.ProgramOrCourse AND e.Grade=a.GradeOrYearLevel
    LEFT JOIN dbo.AppointmentConcern concern ON concern.AppointmentID=a.AppointmentID
    LEFT JOIN academic.Enrollment enrollment ON enrollment.EnrollmentID=e.EnrollmentId
      AND enrollment.IDNumber=e.StudentId COLLATE Latin1_General_100_BIN2
    LEFT JOIN academic.ClassSection section ON section.SectionID=enrollment.SectionID
    LEFT JOIN directory.Student student ON student.IDNumber=enrollment.IDNumber
    LEFT JOIN directory.Person p ON p.PersonID=student.PersonID
    WHERE EXISTS(SELECT 1 FROM #Authorized allowed WHERE allowed.SchoolYear=e.SchoolYear
          AND allowed.DepartmentCode=COALESCE(e.HistoricalCounselingDepartment,e.Department) COLLATE Latin1_General_100_BIN2)
      AND (@Department IS NULL OR e.HistoricalCounselingDepartment=@Department)
      AND (@Employee IS NULL OR a.EmployeeID=@Employee)
      AND (@Program IS NULL OR e.Program=@Program)
      AND (@Gender IS NULL OR p.GenderCode=@Gender
           OR @Gender='Male' AND p.GenderCode='M' OR @Gender='Female' AND p.GenderCode='F')
      AND (@Reason IS NULL OR CHARINDEX(@Reason,a.ConcernDescription COLLATE Latin1_General_100_CI_AI)>0)
      AND (@Type IS NULL OR a.AppointmentTypeID=@Type)
      AND (@Concern IS NULL OR concern.ConcernTypeID=@Concern)
      AND (@Status IS NULL OR a.AppointmentStatusID=@Status)
      AND (@Attendance IS NULL OR a.AttendanceStatusID=@Attendance)
      AND (@Grade IS NULL OR e.Grade=@Grade)
      AND (@Section IS NULL OR section.SectionCode=@Section OR a.ProgramOrCourse=@Section)
      AND ((a.AppointmentDate>=@StartDate AND a.AppointmentDate<@Through) OR EXISTS
        (SELECT 1 FROM dbo.CounselingSession cs WHERE cs.AppointmentID=a.AppointmentID AND cs.IDNumber=a.IDNumber
          AND cs.SessionDate>=@StartDate AND cs.SessionDate<@Through));

    ALTER TABLE #Appointments ADD PRIMARY KEY(AppointmentID);
    SELECT a.*,att.AttendanceStatus,st.AppointmentStatus INTO #Services
    FROM #Appointments a JOIN dbo.CONST_AppointmentStatus st ON st.AppointmentStatusID=a.AppointmentStatusID
    JOIN dbo.CONST_AttendanceStatus att ON att.AttendanceStatusID=a.AttendanceStatusID
    WHERE a.AppointmentDate>=@StartDate AND a.AppointmentDate<@Through
      AND (st.AppointmentStatus NOT IN ('Draft','Cancelled') OR @Status IS NOT NULL);

    SELECT s.SessionID, flags.FollowUp, IIF(flags.FollowUp=1,0,flags.Monitoring) AS Monitoring
      INTO #Documented
    FROM #Appointments a JOIN dbo.CounselingSession s ON s.AppointmentID=a.AppointmentID AND s.IDNumber=a.IDNumber
    JOIN dbo.CONST_AppointmentStatus st ON st.AppointmentStatusID=a.AppointmentStatusID
    JOIN dbo.CONST_AttendanceStatus att ON att.AttendanceStatusID=a.AttendanceStatusID
    CROSS APPLY
    (
        SELECT COALESCE(MAX(CONVERT(int,IsFollowUpNeeded)),0) FollowUp,COALESCE(MAX(CONVERT(int,IsForMonitoring)),0) Monitoring
        FROM dbo.StudentAssessment WHERE SessionID=s.SessionID
    ) flags
    WHERE s.SessionDate>=@StartDate AND s.SessionDate<@Through
      AND st.AppointmentStatus='Completed' AND att.AttendanceStatus='Attended';

    SELECT
    (
        SELECT
          (SELECT COUNT(*) FROM #Services) appointments,
          (SELECT COUNT(*) FROM #Services WHERE AppointmentStatus='Completed' AND AttendanceStatus='Attended') attended,
          (SELECT COUNT(*) FROM #Documented) sessionsDocumented,
          (SELECT COUNT(*) FROM #Documented WHERE FollowUp=1) followUpCases,
          (SELECT COUNT(*) FROM #Documented WHERE Monitoring=1) monitoringCases,
          (SELECT COUNT(*) FROM #Services WHERE AppointmentStatus='Completed' AND AttendanceStatus='No-Show') noShows,
          (SELECT COUNT(*) FROM #Services WHERE HistoricalCounselingDepartment IS NULL) unresolvedAppointments,
          JSON_QUERY((SELECT a.AppointmentTypeID id,t.AppointmentType label,COUNT(*) count
              FROM #Services a JOIN dbo.CONST_AppointmentType t ON t.AppointmentTypeID=a.AppointmentTypeID
              WHERE a.AppointmentStatus='Completed' AND a.AttendanceStatus='Attended'
              GROUP BY a.AppointmentTypeID,t.AppointmentType ORDER BY a.AppointmentTypeID FOR JSON PATH)) appointmentTypes,
          JSON_QUERY((SELECT a.ConcernTypeID id,t.ConcernType label,COUNT(*) count
              FROM #Services a JOIN dbo.CONST_ConcernType t ON t.ConcernTypeID=a.ConcernTypeID
              WHERE a.AppointmentStatus='Completed' AND a.AttendanceStatus='Attended'
              GROUP BY a.ConcernTypeID,t.ConcernType ORDER BY a.ConcernTypeID FOR JSON PATH)) concernCategories,
          JSON_QUERY((SELECT AppointmentDate [date],COALESCE(GenderCode,'Unknown') gender,COUNT(*) count
              FROM #Services GROUP BY AppointmentDate,GenderCode ORDER BY AppointmentDate,GenderCode FOR JSON PATH)) genderByDate
        FOR JSON PATH,WITHOUT_ARRAY_WRAPPER
    );
END;
GO

CREATE PROCEDURE clauth.ReadDirectorReportOptions @Account uniqueidentifier,@Department varchar(10)
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Now datetime2(7)=SYSUTCDATETIME(),@Day date=CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()));
    SELECT DISTINCT y.StartDate SchoolYear,g.DepartmentCode INTO #Authorized
    FROM clauth.PermissionGrant g JOIN clauth.DirectorGrantExpiry x ON x.GrantId=g.GrantId
    JOIN academic.SchoolYear y ON y.StartYear=g.SchoolYearStart
    WHERE g.AccountId=@Account AND g.Capability='director_aggregate' AND g.GrantedUtc<=@Now
      AND g.RevokedUtc IS NULL AND x.ExpiresUtc>@Now;
    IF NOT EXISTS(SELECT 1 FROM #Authorized) OR @Department IS NOT NULL AND NOT EXISTS
       (SELECT 1 FROM #Authorized WHERE DepartmentCode=@Department) THROW 56602,'Reporting scope is unavailable.',1;

    SELECT
    (
        SELECT JSON_QUERY((SELECT DISTINCT a.DepartmentCode id,d.DepartmentName label
              FROM #Authorized a JOIN academic.Department d ON d.DepartmentCode=a.DepartmentCode COLLATE Latin1_General_100_BIN2
              ORDER BY id FOR JSON PATH)) departments,
          JSON_QUERY((SELECT TOP(250) c.EmployeeID id,CONCAT_WS(N' ',c.FirstName,c.MiddleName,c.LastName) label
              FROM dbo.Counselor c WHERE EXISTS
              (SELECT 1 FROM clauth.EffectiveCounselorScope(@Day) s JOIN #Authorized a
               ON a.SchoolYear=s.SchoolYear AND a.DepartmentCode=s.Department COLLATE Latin1_General_100_BIN2
               WHERE s.EmployeeId=c.EmployeeID AND (@Department IS NULL OR s.Department=@Department))
              ORDER BY label,id FOR JSON PATH)) counselors,
          JSON_QUERY((SELECT TOP(250) p.ProgramCode id,p.ProgramName label FROM academic.Program p
              JOIN academic.Department d ON p.DepartmentID=d.DepartmentID
              WHERE EXISTS (SELECT 1 FROM #Authorized a WHERE a.DepartmentCode=d.DepartmentCode COLLATE Latin1_General_100_BIN2)
                AND (@Department IS NULL OR d.DepartmentCode=@Department)
              ORDER BY label,id FOR JSON PATH)) programs,
          JSON_QUERY((SELECT AppointmentTypeID id,AppointmentType label FROM dbo.CONST_AppointmentType ORDER BY id FOR JSON PATH)) appointmentTypes,
          JSON_QUERY((SELECT ConcernTypeID id,ConcernType label FROM dbo.CONST_ConcernType ORDER BY id FOR JSON PATH)) concernCategories,
          JSON_QUERY((SELECT AppointmentStatusID id,AppointmentStatus label FROM dbo.CONST_AppointmentStatus ORDER BY id FOR JSON PATH)) appointmentStatuses,
          JSON_QUERY((SELECT AttendanceStatusID id,AttendanceStatus label FROM dbo.CONST_AttendanceStatus ORDER BY id FOR JSON PATH)) attendanceStatuses
        FOR JSON PATH,WITHOUT_ARRAY_WRAPPER
    );
END;
GO
