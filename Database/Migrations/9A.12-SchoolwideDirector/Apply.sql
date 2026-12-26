SET XACT_ABORT ON;
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF DB_NAME()<>'CounselLink_DirectorPhase29G' OR @@SERVICENAME<>'SQLEXPRESS'
 OR (SELECT compatibility_level FROM sys.databases WHERE database_id=DB_ID())<>150
 OR (SELECT COUNT(*) FROM clauth.SchemaMigration)<>16 THROW 56700,'Wrong disposable predecessor.',1;
BEGIN TRANSACTION;
CREATE TABLE clauth.DirectorDesignation(
 AccountId uniqueidentifier PRIMARY KEY, EmployeeID varchar(7) COLLATE Latin1_General_100_BIN2 NOT NULL UNIQUE,
 DesignatedUtc datetime2 NOT NULL, RevokedUtc datetime2 NULL,
 CHECK(RevokedUtc IS NULL OR RevokedUtc>=DesignatedUtc));
-- Bind only the existing verified fictional Director to this local policy.
INSERT clauth.DirectorDesignation(AccountId,EmployeeID,DesignatedUtc)
 SELECT AccountId,EmployeeId,SYSUTCDATETIME() FROM auth.Account WHERE EmployeeId='EMP0307' AND State='ACTIVE';
IF @@ROWCOUNT<>1 THROW 56701,'Director binding refused.',1;
GO
CREATE FUNCTION clauth.DirectorScope(@Account uniqueidentifier)
RETURNS @Scope TABLE(AccountID uniqueidentifier,SchoolYearStart int,
 DepartmentCode varchar(32) COLLATE Latin1_General_100_BIN2,Capability varchar(48) COLLATE Latin1_General_100_BIN2)
AS
BEGIN
 DECLARE @Day date=DATEADD(hour,8,SYSUTCDATETIME());
 IF EXISTS (
 SELECT 1 FROM clauth.DirectorDesignation d WITH(HOLDLOCK)
 JOIN auth.Account a WITH(HOLDLOCK) ON a.AccountId=d.AccountId AND a.EmployeeId=d.EmployeeID
 JOIN [identity].UserAccount u WITH(HOLDLOCK) ON u.AccountID=a.AccountId
 JOIN [identity].AccountRole r WITH(HOLDLOCK) ON r.AccountID=a.AccountId AND r.RoleCode='EMPLOYEE'
 JOIN directory.EmployeeServicePeriod s WITH(HOLDLOCK) ON s.EmployeeID=a.EmployeeId
 LEFT JOIN directory.Office o WITH(HOLDLOCK) ON o.OfficeID=s.OfficeID
 WHERE d.AccountId=@Account AND d.RevokedUtc IS NULL AND d.DesignatedUtc<=SYSUTCDATETIME()
 AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED'
 AND s.EffectiveFrom<=@Day AND (s.EffectiveTo IS NULL OR s.EffectiveTo>@Day)
 GROUP BY d.AccountId HAVING COUNT_BIG(*)=1 AND MAX(CASE WHEN o.OfficeCode='GUIDANCE'
 AND o.IsActive=1 AND s.EmploymentStatus='ACTIVE' THEN 1 ELSE 0 END)=1)
 INSERT @Scope
 SELECT @Account, YEAR(DATEADD(month,-7,@Day)),d.code,c.cap
 FROM (VALUES ('SHAS'),('SACE'),('BES'),('SABH'),('SECAP')) d(code)
 CROSS JOIN (VALUES ('portal_director'),('director_aggregate'),('director_roster'),('director_assignments'),
 ('director_assignment_write'),('director_eligibility_write'),('director_confirmed_work_read'),
 ('director_student_id_read'),('director_confirmed_appointment_transfer')) c(cap);
 RETURN;
END;
GO
DECLARE @pwd varchar(66)=CONVERT(varchar(66),CRYPT_GEN_RANDOM(32),1);
EXEC('CREATE CERTIFICATE CL_SchoolwideCert ENCRYPTION BY PASSWORD='''+@pwd+''' WITH SUBJECT=''Director designation and active service''');
CREATE USER CL_SchoolwideSigner FROM CERTIFICATE CL_SchoolwideCert;
REVOKE CONNECT FROM CL_SchoolwideSigner;
GRANT SELECT ON auth.Account(AccountId,EmployeeId,State) TO CL_SchoolwideSigner;
GRANT SELECT ON [identity].UserAccount(AccountID,AccountStatus) TO CL_SchoolwideSigner;
GRANT SELECT ON [identity].AccountRole(AccountID,RoleCode) TO CL_SchoolwideSigner;
GRANT SELECT ON directory.EmployeeServicePeriod(EmployeeID,OfficeID,EmploymentStatus,EffectiveFrom,EffectiveTo) TO CL_SchoolwideSigner;
GRANT SELECT ON directory.Office(OfficeID,OfficeCode,IsActive) TO CL_SchoolwideSigner;
EXEC('ADD SIGNATURE TO clauth.DirectorScope BY CERTIFICATE CL_SchoolwideCert WITH PASSWORD='''+@pwd+'''');
ALTER CERTIFICATE CL_SchoolwideCert REMOVE PRIVATE KEY;
GRANT SELECT ON clauth.DirectorScope TO cl9a_counseling_runtime;
GO

IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='016-director-dashboard-service-boundary' AND ScriptSha256=0x1B9EEE9D9D8C237A67561193E6CAA347194ADF8123E38E756CF7A6B4AAC80DC9) THROW 56702,'Receipt mismatch.',1;
IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='015-director-phase26-reads' AND ScriptSha256=0xE3E2AE7DB3FDABF7A709B31814DE58F403DEE01C99F12B2E4B22D75CBC5CB08B) THROW 56702,'Receipt mismatch.',1;
IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='014-director-phase2-erp-boundary' AND ScriptSha256=0xD919448E267A0017937CA5C3B10515360ADDE5626683A1F8D3012FF89B597C7C) THROW 56702,'Receipt mismatch.',1;
IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='013-director-phase2' AND ScriptSha256=0x89F6B7C048B637860060D21ABF7C65FAEDFB08D60877E6C45296021FBF9B91D0) THROW 56702,'Receipt mismatch.',1;
IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='012-rev11-direct-confirmed-transfer' AND ScriptSha256=0x4AE642266FA46D1A2949CD55887D5E7082372F7818E1932EE9CCAA74C8C28531) THROW 56702,'Receipt mismatch.',1;
IF ISNULL(HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('clauth.CheckDirectConfirmedTransferAuthority'))),0x)<>0xFFB9F04B3814EEFF7F8A9E1C1D2322E2EF7D999C9FB16979FC228AD8E68BB0E3 THROW 56703,'Unexpected CheckDirectConfirmedTransferAuthority.',1;
GO
ALTER PROCEDURE clauth.CheckDirectConfirmedTransferAuthority
    @Appointment int,@Director uniqueidentifier,@Session uniqueidentifier,@Source varchar(7),@Target varchar(7),
    @Year date,@Department varchar(10),@ServiceDay date,@ExpectedVersion char(64),@Start time(0),@End time(0),
    @Outcome varchar(11) OUTPUT,@ValidUntil datetime2(7) OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET @Outcome='Unavailable';
    SET @ValidUntil=NULL;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR NOT EXISTS (
        SELECT 1 FROM sys.dm_exec_sessions WHERE session_id=@@SPID AND transaction_isolation_level=4)
       OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction')<>'Exclusive'
        THROW 56530,'Transfer authority requires a serializable scope transaction.',1;

    BEGIN TRY
        DECLARE @Version char(64),@Student varchar(7),@StudentAccount uniqueidentifier,@Enrollment int,
            @Program varchar(10),@Grade int,@Now datetime2(7)=SYSUTCDATETIME(),@Today date,
            @DirectorEmployee varchar(7),@SessionDeadline datetime2(7),@IdleDeadline datetime2(7);
        SET @Today=CONVERT(date,DATEADD(hour,8,@Now));

        IF APPLOCK_MODE('public',CONCAT('CLRescheduleV2:',@Appointment),'Transaction')<>'Exclusive'
           OR APPLOCK_MODE('public',CONCAT('CLSlot:',@Source,':',CONVERT(char(10),@ServiceDay,23)),'Transaction')<>'Exclusive'
           OR APPLOCK_MODE('public',CONCAT('CLSlot:',@Target,':',CONVERT(char(10),@ServiceDay,23)),'Transaction')<>'Exclusive'
            THROW 56531,'Exact appointment and counselor day locks required.',1;

        SELECT @Student=e.StudentId,@StudentAccount=e.StudentAccount,@Enrollment=e.EnrollmentId,
            @Program=e.Program,@Grade=e.Grade,
            @Version=CONVERT(char(64),HASHBYTES('SHA2_256',CONCAT(a.AppointmentID,'|',e.EnrollmentId,'|',a.IDNumber,'|',
                COALESCE(a.EmployeeID,'-'),'|',a.AppointmentStatusID,'|',a.AttendanceStatusID,'|',
                CONVERT(char(10),a.AppointmentDate,23),'|',CONVERT(char(8),a.StartTime,108),'|',CONVERT(char(8),a.EndTime,108),'|',
                CONVERT(char(8),a.AppointmentTime,108),'|',COALESCE(h.Id,0))),2)
        FROM clauth.AppointmentScopeEvidence e WITH(HOLDLOCK)
        JOIN dbo.Appointment a WITH(HOLDLOCK) ON a.AppointmentID=e.AppointmentId
        OUTER APPLY (SELECT TOP(1) o.Id,o.NewOwner FROM clauth.AppointmentOwnerEvent o WITH(HOLDLOCK)
            WHERE o.AppointmentId=e.AppointmentId ORDER BY o.Id DESC) h
        WHERE e.AppointmentId=@Appointment AND a.IDNumber=e.StudentId AND a.ProgramOrCourse=e.Program
          AND a.GradeOrYearLevel=e.Grade AND e.SchoolYear=@Year AND e.Department=@Department
          AND a.EmployeeID=@Source AND a.EmployeeID=COALESCE(h.NewOwner,e.OriginalEmployeeId)
          AND a.AppointmentTypeID=1 AND a.AppointmentStatusID=2 AND a.AttendanceStatusID=1
          AND a.AppointmentDate=@ServiceDay AND a.StartTime=@Start AND a.EndTime=@End AND a.AppointmentTime=@Start;
        IF @Version IS NULL OR @ExpectedVersion IS NULL OR @Version COLLATE Latin1_General_100_BIN2 <> @ExpectedVersion
        BEGIN
            SET @Outcome='Invalid';
            RETURN;
        END;

        IF (SELECT COUNT(DISTINCT grantRow.Capability) FROM clauth.DirectorScope(@Director) grantRow
            WHERE grantRow.AccountID=@Director AND grantRow.SchoolYearStart=YEAR(@Year)
              AND grantRow.DepartmentCode=@Department
              AND grantRow.Capability IN ('director_confirmed_work_read','director_confirmed_appointment_transfer'))<>2
        BEGIN
            SET @Outcome='Invalid';
            RETURN;
        END;

        

        -- Hold the exact live Director session/account facts through the Counseling commit.
        -- The API consumes the command-bound proof before this final locked authority check.
        SELECT @DirectorEmployee=a.EmployeeId,@SessionDeadline=s.DeadlineUtc,
            @IdleDeadline=DATEADD(minute,30,s.LastActiveUtc)
        FROM auth.Account a WITH(HOLDLOCK)
        JOIN [identity].UserAccount u WITH(HOLDLOCK) ON u.AccountID=a.AccountId
        JOIN [identity].AccountRole r WITH(HOLDLOCK) ON r.AccountID=a.AccountId AND r.RoleCode='EMPLOYEE'
        JOIN auth.Session s WITH(HOLDLOCK) ON s.AccountId=a.AccountId AND s.Generation=a.Generation
        JOIN auth.SessionGrant sg WITH(HOLDLOCK) ON sg.SessionId=s.SessionId AND sg.Audience='counsellink-api' AND sg.Issued=1
        WHERE a.AccountId=@Director AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED'
          AND s.SessionId=@Session AND s.RevokedUtc IS NULL AND s.DeadlineUtc>@Now
          AND DATEADD(minute,30,s.LastActiveUtc)>@Now;

        IF @DirectorEmployee IS NULL OR @DirectorEmployee<>'EMP0307' OR EXISTS (
            SELECT 1 FROM (VALUES (@DirectorEmployee,@Today),(@Target,@Today),(@Target,@ServiceDay)) people(EmployeeID,EffectiveDay)
            WHERE 1<>(SELECT COUNT(*) FROM auth.Account a WITH(HOLDLOCK)
                JOIN [identity].UserAccount u WITH(HOLDLOCK) ON u.AccountID=a.AccountId
                JOIN [identity].AccountRole r WITH(HOLDLOCK) ON r.AccountID=a.AccountId AND r.RoleCode='EMPLOYEE'
                JOIN directory.EmployeeServicePeriod s WITH(HOLDLOCK) ON s.EmployeeID=a.EmployeeId
                    AND s.EffectiveFrom<=people.EffectiveDay AND (s.EffectiveTo IS NULL OR s.EffectiveTo>people.EffectiveDay)
                JOIN directory.Office office WITH(HOLDLOCK) ON office.OfficeID=s.OfficeID
                WHERE a.EmployeeId=people.EmployeeID COLLATE Latin1_General_100_BIN2
                  AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED'
                  AND office.OfficeCode='GUIDANCE' AND office.IsActive=1 AND s.EmploymentStatus='ACTIVE'))
          OR NOT EXISTS (SELECT 1 FROM auth.Account a WITH(HOLDLOCK)
                JOIN [identity].UserAccount u WITH(HOLDLOCK) ON u.AccountID=a.AccountId
                JOIN [identity].AccountRole r WITH(HOLDLOCK) ON r.AccountID=a.AccountId AND r.RoleCode='STUDENT'
                WHERE a.AccountId=@StudentAccount AND a.StudentId=@Student COLLATE Latin1_General_100_BIN2
                  AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED')
          OR NOT EXISTS (SELECT 1 FROM academic.Enrollment e WITH(HOLDLOCK)
                JOIN academic.AcademicPeriod p WITH(HOLDLOCK) ON p.PeriodID=e.PeriodID
                JOIN academic.SchoolYear y WITH(HOLDLOCK) ON y.SchoolYearID=p.SchoolYearID
                JOIN academic.Program g WITH(HOLDLOCK) ON g.ProgramID=e.ProgramID
                JOIN academic.Department d WITH(HOLDLOCK) ON d.DepartmentID=g.DepartmentID
                WHERE e.EnrollmentID=@Enrollment AND e.IDNumber=@Student COLLATE Latin1_General_100_BIN2
                  AND y.StartYear=YEAR(@Year) AND y.StartDate=@Year AND p.StartDate<=@Today AND p.EndDate>@Today
                  AND e.StatusCode='ENROLLED' AND e.GradeOrYearLevel=@Grade
                  AND g.ProgramCode=@Program COLLATE Latin1_General_100_CI_AS
                  AND d.DepartmentCode=@Department COLLATE Latin1_General_100_CI_AS)
          OR EXISTS (SELECT 1 FROM (VALUES (@Target,@Today),(@Target,@ServiceDay))
              required(EmployeeID,EffectiveDay)
              WHERE NOT EXISTS (SELECT 1 FROM clauth.EffectiveCounselorScope(required.EffectiveDay) s
                  WHERE s.EmployeeId=required.EmployeeID AND s.SchoolYear=@Year AND s.Department=@Department
                  AND (s.Program IS NULL OR s.Program=@Program) AND (s.Grade IS NULL OR s.Grade=@Grade)
                  AND s.CanBook=1))
        BEGIN
            SET @Outcome='Invalid';
            RETURN;
        END;

        SELECT @ValidUntil=MIN(deadline) FROM (VALUES(@SessionDeadline),(@IdleDeadline)) d(deadline);
        IF @ValidUntil IS NULL OR @ValidUntil<=SYSUTCDATETIME()
           OR @Today<>CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()))
        BEGIN
            SET @Outcome='Invalid';
            RETURN;
        END;
        SET @Outcome='Valid';
    END TRY
    BEGIN CATCH
        IF ERROR_NUMBER() IN (56530,56531) THROW;
        -- Permission failures, timeouts and incomplete authority reads are not definitive refusals.
        SET @Outcome='Unavailable';
    END CATCH;
END;

GO
IF ISNULL(HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('clauth.ReadDirectConfirmedTransfers'))),0x)<>0xB5D3EBC00490B1901D58A05F4D37B78B9E542B5751365E7DB7BD676EFEDA27DB THROW 56703,'Unexpected ReadDirectConfirmedTransfers.',1;
GO
ALTER PROCEDURE clauth.ReadDirectConfirmedTransfers
    @Actor uniqueidentifier,@Appointment int,@Year date,@Department varchar(10)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP(100) t.TransferId,t.AppointmentId,t.RequestId,t.PreviousOwner,t.NewOwner,
        t.PreviousCounselorName,t.NewCounselorName,t.AppointmentDate,t.StartTime,t.EndTime,
        'Committed' AS Outcome,'Confirmed' AS AppointmentStatus,t.Version,t.ReasonCode,t.OccurredUtc
    FROM clauth.DirectConfirmedTransfer t
    WHERE t.AppointmentId=@Appointment AND t.SchoolYear=@Year AND t.Department=@Department
      AND 2=(SELECT COUNT(DISTINCT g.Capability) FROM clauth.DirectorScope(@Actor) g
          WHERE g.AccountID=@Actor AND g.SchoolYearStart=YEAR(@Year) AND g.DepartmentCode=@Department
            AND g.Capability IN ('director_confirmed_work_read','director_confirmed_appointment_transfer'))
    ORDER BY t.OccurredUtc DESC,t.OwnerEventId DESC;
END;

GO
IF ISNULL(HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('clauth.ReadDirectorActiveCases'))),0x)<>0x412E6B22F611C1922BDE57BBBB8FF89A26E77B3798CF07CDFB5E571A33CCA8F9 THROW 56703,'Unexpected ReadDirectorActiveCases.',1;
GO
ALTER PROCEDURE clauth.ReadDirectorActiveCases
    @Account uniqueidentifier,@Employee varchar(7),@Year int,@Department varchar(10),
    @IncludeStudent bit,@TransferEnabled bit,@After int,@Limit int
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Now datetime2(7)=SYSUTCDATETIME(),@NowPh datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME());
    IF @After<0 OR @Limit NOT BETWEEN 1 AND 50 THROW 56609,'Invalid Active Cases page.',1;
    DECLARE @CanReadStudent bit=0,@CanTransfer bit=0;
    SELECT @CanReadStudent=MAX(CASE WHEN g.Capability='director_student_id_read' THEN 1 ELSE 0 END),
           @CanTransfer=MAX(CASE WHEN g.Capability='director_confirmed_appointment_transfer' THEN 1 ELSE 0 END)
    FROM clauth.DirectorScope(@Account) g
    WHERE g.AccountId=@Account AND g.SchoolYearStart=@Year AND g.DepartmentCode=@Department;
    IF NOT EXISTS
    (
        SELECT 1 FROM clauth.DirectorScope(@Account) g
        WHERE g.AccountId=@Account AND g.SchoolYearStart=@Year AND g.DepartmentCode=@Department
          AND g.Capability='director_confirmed_work_read'
    ) THROW 56602,'Confirmed work is outside the authorized scope.',1;
    SELECT TOP (@Limit+1) a.AppointmentID,a.EmployeeID,
        CASE WHEN @CanReadStudent=1 AND @IncludeStudent=1
             AND (e.HistoricalCounselingDepartment IS NULL OR e.HistoricalCounselingDepartment=@Department)
             THEN a.IDNumber END StudentId,
        a.GradeOrYearLevel Grade,a.ProgramOrCourse Program,section.SectionCode Section,
        concerns.Labels Concern,a.ConcernDescription AppointmentReason,typ.AppointmentType,a.AppointmentDate Date,
        COALESCE(a.StartTime,a.AppointmentTime) Start,a.EndTime [End],e.HistoricalCounselingDepartment Department,
        CASE
            WHEN @TransferEnabled=0 OR ISNULL(@CanTransfer,0)=0 THEN 'transfer_not_authorized'
            WHEN e.HistoricalCounselingDepartment IS NULL THEN 'ownership_unresolved'
            WHEN e.HistoricalCounselingDepartment<>e.Department THEN 'transfer_scope_conflict'
            WHEN typ.AppointmentType IS NULL OR typ.AppointmentType<>'Student Initiated' THEN 'appointment_type_ineligible'
            WHEN att.AttendanceStatus<>'Pending' THEN 'attendance_ineligible'
            WHEN a.AppointmentDate IS NULL OR a.StartTime IS NULL OR a.EndTime IS NULL
                 OR a.StartTime>=a.EndTime OR a.AppointmentTime IS NULL OR a.AppointmentTime<>a.StartTime
                 THEN 'interval_unverified'
            WHEN a.AppointmentDate<CONVERT(date,@NowPh)
              OR a.AppointmentDate=CONVERT(date,@NowPh) AND a.StartTime<=CONVERT(time(7),@NowPh)
                 THEN 'appointment_started'
            WHEN conflict.HasConflict=1 THEN 'dependent_work'
            ELSE NULL
        END TransferBlock
    FROM dbo.Appointment a JOIN dbo.CONST_AppointmentStatus st ON st.AppointmentStatusID=a.AppointmentStatusID
    JOIN dbo.CONST_AttendanceStatus att ON att.AttendanceStatusID=a.AttendanceStatusID
    JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=a.AppointmentID AND e.StudentId=a.IDNumber
    LEFT JOIN dbo.CONST_AppointmentType typ ON typ.AppointmentTypeID=a.AppointmentTypeID
    OUTER APPLY
    (
        SELECT STRING_AGG(CONVERT(nvarchar(max),concern.ConcernType),N', ')
            WITHIN GROUP (ORDER BY ac.ConcernTypeID) Labels
        FROM dbo.AppointmentConcern ac
        JOIN dbo.CONST_ConcernType concern ON concern.ConcernTypeID=ac.ConcernTypeID
        WHERE ac.AppointmentID=a.AppointmentID
    ) concerns
    LEFT JOIN academic.Enrollment enrollment ON enrollment.EnrollmentID=e.EnrollmentId
      AND enrollment.IDNumber=e.StudentId COLLATE Latin1_General_100_BIN2
    LEFT JOIN academic.ClassSection section ON section.SectionID=enrollment.SectionID
    CROSS APPLY clauth.ConfirmedTransferHasConflict(a.AppointmentID,@NowPh) conflict
    WHERE st.AppointmentStatus='Confirmed' AND a.EmployeeID=@Employee AND a.AppointmentID>@After
      AND e.SchoolYear=DATEFROMPARTS(@Year,8,1) AND e.Department=@Department
      AND (e.HistoricalCounselingDepartment=@Department OR e.HistoricalCounselingDepartment IS NULL OR EXISTS
          (SELECT 1 FROM clauth.DirectorScope(@Account) g
           WHERE g.AccountId=@Account AND g.SchoolYearStart=@Year
             AND g.DepartmentCode=e.HistoricalCounselingDepartment COLLATE Latin1_General_100_BIN2
             AND g.Capability='director_confirmed_work_read'))
    ORDER BY a.AppointmentID;
END;

GO
IF ISNULL(HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('clauth.ReadDirectorDashboardReport'))),0x)<>0x59CFAB218D55E908A1D46F61990024FAB3614145190D9DE492270A47D15D903A THROW 56703,'Unexpected ReadDirectorDashboardReport.',1;
GO
ALTER PROCEDURE clauth.ReadDirectorDashboardReport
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
    FROM clauth.DirectorScope(@Account) g
    JOIN academic.SchoolYear y ON y.StartYear=g.SchoolYearStart
    WHERE g.AccountId=@Account AND g.Capability='director_aggregate' AND y.StartDate<@Through AND y.EndDate>@StartDate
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
           a.IDNumber,p.GenderCode,e.HistoricalCounselingDepartment
      INTO #Appointments
    FROM dbo.Appointment a
    JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=a.AppointmentID
      AND e.StudentId=a.IDNumber AND e.Program=a.ProgramOrCourse AND e.Grade=a.GradeOrYearLevel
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
      AND (@Concern IS NULL OR EXISTS
          (SELECT 1 FROM dbo.AppointmentConcern concern WHERE concern.AppointmentID=a.AppointmentID
            AND concern.ConcernTypeID=@Concern))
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
          JSON_QUERY((SELECT concern.ConcernTypeID id,t.ConcernType label,COUNT(*) count
              FROM #Services a JOIN dbo.AppointmentConcern concern ON concern.AppointmentID=a.AppointmentID
              JOIN dbo.CONST_ConcernType t ON t.ConcernTypeID=concern.ConcernTypeID
              WHERE a.AppointmentStatus='Completed' AND a.AttendanceStatus='Attended'
              GROUP BY concern.ConcernTypeID,t.ConcernType ORDER BY concern.ConcernTypeID FOR JSON PATH)) concernCategories,
          JSON_QUERY((SELECT AppointmentDate [date],COALESCE(GenderCode,'Unknown') gender,COUNT(*) count
              FROM #Services GROUP BY AppointmentDate,GenderCode ORDER BY AppointmentDate,GenderCode FOR JSON PATH)) genderByDate
        FOR JSON PATH,WITHOUT_ARRAY_WRAPPER
    );
END;

GO
IF ISNULL(HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('clauth.ReadDirectorReportOptions'))),0x)<>0x717CAB0C46BDAE9B3CAE9ED949D06E50FA3220DB7FA7DE3453A24316114D6330 THROW 56703,'Unexpected ReadDirectorReportOptions.',1;
GO

ALTER PROCEDURE clauth.ReadDirectorReportOptions @Account uniqueidentifier,@Department varchar(10)
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Now datetime2(7)=SYSUTCDATETIME(),@Day date=CONVERT(date,DATEADD(hour,8,SYSUTCDATETIME()));
    SELECT DISTINCT y.StartDate SchoolYear,g.DepartmentCode INTO #Authorized
    FROM clauth.DirectorScope(@Account) g
    JOIN academic.SchoolYear y ON y.StartYear=g.SchoolYearStart
    WHERE g.AccountId=@Account AND g.Capability='director_aggregate';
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
IF ISNULL(HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('clauth.SearchDirectorEmployees'))),0x)<>0x8B64638619A374CB8C81B91A97115C8918218CAC83D0BB46FCBC9DCB085768DE THROW 56703,'Unexpected SearchDirectorEmployees.',1;
GO

ALTER PROCEDURE clauth.SearchDirectorEmployees
    @Account uniqueidentifier,@Year int,@Department varchar(10),@Day date,@Query nvarchar(50)
AS
BEGIN
    SET NOCOUNT ON;
    IF @Query IS NULL OR LEN(@Query)<2 OR EXISTS
    (
        SELECT capability FROM (VALUES ('director_assignment_write'),('director_eligibility_write')) needed(capability)
        EXCEPT
        SELECT g.Capability FROM clauth.DirectorScope(@Account) g
        WHERE g.AccountId=@Account AND g.SchoolYearStart=@Year AND g.DepartmentCode=@Department
    ) THROW 56602,'Directory search requires scoped appointment and assignment authority.',1;

    SELECT TOP (25) e.EmployeeID, names.DisplayName,
        CONVERT(bit,CASE WHEN service.Total=1 AND service.ActiveGuidance=1 AND e.EmployeeID<>'EMP0307' THEN 1 ELSE 0 END) AS Eligible,
        CASE WHEN e.EmployeeID='EMP0307' THEN 'director_cannot_be_appointed'
             WHEN service.Total<>1 OR service.ActiveGuidance<>1 THEN 'guidance_service_required' END AS Ineligibility
    FROM directory.Employee e
    JOIN directory.Person p ON p.PersonID=e.PersonID
    CROSS APPLY (SELECT CONCAT_WS(N' ',p.FirstName,p.MiddleName,p.LastName,p.SuffixName) AS DisplayName) names
    CROSS APPLY
    (
        SELECT COUNT(*) Total, COUNT(CASE WHEN s.EmploymentStatus='ACTIVE' AND o.OfficeCode='GUIDANCE' AND o.IsActive=1 THEN 1 END) ActiveGuidance
        FROM directory.EmployeeServicePeriod s JOIN directory.Office o ON o.OfficeID=s.OfficeID
        WHERE s.EmployeeID=e.EmployeeID AND s.EffectiveFrom<=@Day AND (s.EffectiveTo IS NULL OR s.EffectiveTo>@Day)
    ) service
    WHERE CHARINDEX(@Query,e.EmployeeID COLLATE Latin1_General_100_CI_AI)>0
       OR CHARINDEX(@Query,names.DisplayName COLLATE Latin1_General_100_CI_AI)>0
    ORDER BY CASE WHEN e.EmployeeID COLLATE Latin1_General_100_CI_AI=@Query THEN 0 ELSE 1 END, names.DisplayName,e.EmployeeID;
END;

GO
IF ISNULL(HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('clauth.SetDirectorPersonnel'))),0x)<>0x1046F0EBA1A5E8435F46303954D348F2C9822EC8B0F2B3DA32B6AC42AF2E946C THROW 56703,'Unexpected SetDirectorPersonnel.',1;
GO

ALTER PROCEDURE clauth.SetDirectorPersonnel
    @Account uniqueidentifier,@Employee varchar(7),@Year int,@Department varchar(10),@TargetDepartment varchar(10),
    @Program varchar(10),@Grade int,@From date,@Until date,@Day date,@Id bigint,@Version varchar(16),@Apply bit
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @lock nvarchar(32)=APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction');
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR @lock NOT IN ('Exclusive','Shared') OR (@Apply=1 AND @lock<>'Exclusive')
        THROW 56481,'Required scope lock unavailable.',1;
    DECLARE @Start date=DATEFROMPARTS(@Year,8,1),@Destination varchar(10)=COALESCE(@TargetDepartment,@Department);
    IF @From<@Day OR @From<@Start OR @Until<=@From OR @Until>DATEADD(year,1,@Start)
        THROW 56606,'Invalid assignment interval.',1;
    IF EXISTS
    (
        SELECT capability,department FROM
        (
            SELECT 'director_assignment_write' capability,@Department department UNION
            SELECT 'director_assignment_write',@Destination UNION
            SELECT 'director_eligibility_write',@Department WHERE @Id IS NULL
        ) needed
        EXCEPT
        SELECT g.Capability,g.DepartmentCode FROM clauth.DirectorScope(@Account) g
        WHERE g.AccountId=@Account AND g.SchoolYearStart=@Year
    ) THROW 56602,'Assignment authority changed.',1;

    IF EXISTS
    (
        SELECT day FROM (VALUES (@Day),(@From)) dates(day)
        WHERE 1<>(SELECT COUNT(*) FROM directory.EmployeeServicePeriod s WITH(HOLDLOCK)
            WHERE s.EmployeeID=@Employee COLLATE Latin1_General_100_BIN2 AND s.EffectiveFrom<=dates.day
              AND (s.EffectiveTo IS NULL OR s.EffectiveTo>dates.day))
    ) OR NOT EXISTS
    (
        SELECT 1 FROM directory.EmployeeServicePeriod s WITH(HOLDLOCK)
        JOIN directory.Office o WITH(HOLDLOCK) ON o.OfficeID=s.OfficeID
        WHERE s.EmployeeID=@Employee COLLATE Latin1_General_100_BIN2 AND s.EffectiveFrom<=@Day
          AND (s.EffectiveTo IS NULL OR s.EffectiveTo>=@Until) AND s.EmploymentStatus='ACTIVE'
          AND o.OfficeCode='GUIDANCE' AND o.IsActive=1
    ) OR @Employee='EMP0307' THROW 56603,'Verified active Guidance service is required for the assignment period.',1;

    IF @Id IS NOT NULL AND NOT EXISTS
    (
        SELECT 1 FROM clauth.ResponsibilityPeriod WITH(UPDLOCK,HOLDLOCK)
        WHERE Id=@Id AND EmployeeId=@Employee AND Department=@Department AND SchoolYear=@Start
          AND (Program=@Program OR (Program IS NULL AND @Program IS NULL))
          AND (Grade=@Grade OR (Grade IS NULL AND @Grade IS NULL))
          AND EffectiveFrom<=@From AND EffectiveTo>@From AND Version=TRY_CONVERT(binary(8),@Version,2)
    ) THROW 56607,'The responsibility version changed.',1;

    IF EXISTS
    (
        SELECT 1 FROM clauth.ResponsibilityPeriod WITH(HOLDLOCK)
        WHERE SchoolYear=@Start AND Department=@Destination AND (@Id IS NULL OR Id<>@Id)
          AND (Program=@Program OR (Program IS NULL AND @Program IS NULL))
          AND (Grade=@Grade OR (Grade IS NULL AND @Grade IS NULL))
          AND EffectiveFrom<@Until AND EffectiveTo>@From AND EffectiveFrom<EffectiveTo
    ) THROW 56605,'A primary responsibility already covers this scope and period.',1;

    DECLARE @Active bit=0;
    IF EXISTS
    (
        SELECT 1 FROM clauth.EligibilityPeriod WITH(HOLDLOCK)
        WHERE EmployeeId=@Employee AND State='ACTIVE' AND EffectiveFrom<=@From AND (EffectiveTo IS NULL OR EffectiveTo>=@Until)
    ) SET @Active=1;
    IF @Active=0 AND (@Id IS NOT NULL OR EXISTS
    (
        SELECT 1 FROM clauth.EligibilityPeriod WITH(HOLDLOCK)
        WHERE EmployeeId=@Employee AND (EffectiveTo IS NULL OR EffectiveTo>@From)
    )) THROW 56604,'Review the existing eligibility period before assigning this counselor.',1;

    DECLARE @First nvarchar(250),@Last nvarchar(250),@Middle nvarchar(250),@Name nvarchar(250);
    SELECT @First=p.FirstName,@Last=p.LastName,@Middle=p.MiddleName,
        @Name=CONCAT_WS(N' ',p.FirstName,p.MiddleName,p.LastName,p.SuffixName)
    FROM directory.Employee e WITH(HOLDLOCK) JOIN directory.Person p WITH(HOLDLOCK) ON p.PersonID=e.PersonID
    WHERE e.EmployeeID=@Employee COLLATE Latin1_General_100_BIN2;
    IF @Name IS NULL THROW 56608,'The authoritative employee name is unavailable.',1;

    IF @Apply=0 RETURN;
    IF NOT EXISTS (SELECT 1 FROM dbo.Counselor WITH(UPDLOCK,HOLDLOCK) WHERE EmployeeID=@Employee)
    BEGIN
        IF DATALENGTH(CONVERT(varchar(250),@First))>50 OR DATALENGTH(CONVERT(varchar(250),@Last))>50
           OR DATALENGTH(CONVERT(varchar(250),@Middle))>50
           OR CONVERT(nvarchar(250),CONVERT(varchar(250),@First)) COLLATE Latin1_General_100_BIN2<>@First
           OR CONVERT(nvarchar(250),CONVERT(varchar(250),@Last)) COLLATE Latin1_General_100_BIN2<>@Last
           OR CONVERT(nvarchar(250),CONVERT(varchar(250),@Middle)) COLLATE Latin1_General_100_BIN2<>@Middle
            THROW 56608,'The name cannot be stored without loss in the counselor master.',1;
        INSERT dbo.Counselor(EmployeeID,FirstName,LastName,MiddleName) VALUES(@Employee,@First,@Last,@Middle);
    END;
    IF @Active=0
        INSERT clauth.EligibilityPeriod(EmployeeId,EffectiveFrom,State,Provenance)
            VALUES(@Employee,@From,'ACTIVE','Director appointment from verified ERP Guidance service');
    IF @Id IS NOT NULL UPDATE clauth.ResponsibilityPeriod SET EffectiveTo=@From WHERE Id=@Id;
    DECLARE @created TABLE (Id bigint NOT NULL);
    INSERT clauth.ResponsibilityPeriod(EmployeeId,Department,Program,Grade,SchoolYear,EffectiveFrom,EffectiveTo,PredecessorId,Provenance)
        OUTPUT inserted.Id INTO @created
        VALUES(@Employee,@Destination,@Program,@Grade,@Start,@From,@Until,@Id,'Strongly authenticated Director transition');
    INSERT clauth.DirectorResponsibilityName(ResponsibilityId,DisplayName,RecordedUtc)
        SELECT Id,@Name,SYSUTCDATETIME() FROM @created;
    SELECT Id FROM @created;
END;

GO

DECLARE @pwd varchar(66)=CONVERT(varchar(66),CRYPT_GEN_RANDOM(32),1),@ddl nvarchar(max);
EXEC('CREATE CERTIFICATE CL_D17_0 ENCRYPTION BY PASSWORD='''+@pwd+''' WITH SUBJECT=''Director REV11_DirectAuthority''');
CREATE USER CL_D17Signer_0 FROM CERTIFICATE CL_D17_0;
REVOKE CONNECT FROM CL_D17Signer_0;
SELECT @ddl=STRING_AGG(CONVERT(nvarchar(max),'GRANT SELECT ON OBJECT::'+QUOTENAME(OBJECT_SCHEMA_NAME(p.major_id))+'.'+QUOTENAME(OBJECT_NAME(p.major_id))+' ('+QUOTENAME(COL_NAME(p.major_id,p.minor_id))+') TO CL_D17Signer_0;'),CHAR(10))
 FROM sys.certificates c JOIN sys.database_principals u ON u.sid=c.sid JOIN sys.database_permissions p ON p.grantee_principal_id=u.principal_id
 WHERE c.name='CL_REV11_DirectAuthorityCert' AND p.class=1 AND p.permission_name='SELECT' AND p.state='G' AND p.minor_id>0;
IF @ddl IS NULL THROW 56704,'Missing original signer permissions.',1;
EXEC sys.sp_executesql @ddl;
EXEC('ADD SIGNATURE TO clauth.CheckDirectConfirmedTransferAuthority BY CERTIFICATE CL_D17_0 WITH PASSWORD='''+@pwd+'''');
ALTER CERTIFICATE CL_D17_0 REMOVE PRIVATE KEY;
GO

DECLARE @pwd varchar(66)=CONVERT(varchar(66),CRYPT_GEN_RANDOM(32),1),@ddl nvarchar(max);
EXEC('CREATE CERTIFICATE CL_D17_1 ENCRYPTION BY PASSWORD='''+@pwd+''' WITH SUBJECT=''Director DirectorPhase26Read''');
CREATE USER CL_D17Signer_1 FROM CERTIFICATE CL_D17_1;
REVOKE CONNECT FROM CL_D17Signer_1;
SELECT @ddl=STRING_AGG(CONVERT(nvarchar(max),'GRANT SELECT ON OBJECT::'+QUOTENAME(OBJECT_SCHEMA_NAME(p.major_id))+'.'+QUOTENAME(OBJECT_NAME(p.major_id))+' ('+QUOTENAME(COL_NAME(p.major_id,p.minor_id))+') TO CL_D17Signer_1;'),CHAR(10))
 FROM sys.certificates c JOIN sys.database_principals u ON u.sid=c.sid JOIN sys.database_permissions p ON p.grantee_principal_id=u.principal_id
 WHERE c.name='CL_DirectorPhase26ReadCert' AND p.class=1 AND p.permission_name='SELECT' AND p.state='G' AND p.minor_id>0;
IF @ddl IS NULL THROW 56704,'Missing original signer permissions.',1;
EXEC sys.sp_executesql @ddl;
EXEC('ADD SIGNATURE TO clauth.ReadDirectorActiveCases BY CERTIFICATE CL_D17_1 WITH PASSWORD='''+@pwd+'''');
EXEC('ADD SIGNATURE TO clauth.ReadDirectorDashboardReport BY CERTIFICATE CL_D17_1 WITH PASSWORD='''+@pwd+'''');
ALTER CERTIFICATE CL_D17_1 REMOVE PRIVATE KEY;
GO

DECLARE @pwd varchar(66)=CONVERT(varchar(66),CRYPT_GEN_RANDOM(32),1),@ddl nvarchar(max);
EXEC('CREATE CERTIFICATE CL_D17_2 ENCRYPTION BY PASSWORD='''+@pwd+''' WITH SUBJECT=''Director DirectorPhase2Erp''');
CREATE USER CL_D17Signer_2 FROM CERTIFICATE CL_D17_2;
REVOKE CONNECT FROM CL_D17Signer_2;
SELECT @ddl=STRING_AGG(CONVERT(nvarchar(max),'GRANT SELECT ON OBJECT::'+QUOTENAME(OBJECT_SCHEMA_NAME(p.major_id))+'.'+QUOTENAME(OBJECT_NAME(p.major_id))+' ('+QUOTENAME(COL_NAME(p.major_id,p.minor_id))+') TO CL_D17Signer_2;'),CHAR(10))
 FROM sys.certificates c JOIN sys.database_principals u ON u.sid=c.sid JOIN sys.database_permissions p ON p.grantee_principal_id=u.principal_id
 WHERE c.name='CL_DirectorPhase2ErpCert' AND p.class=1 AND p.permission_name='SELECT' AND p.state='G' AND p.minor_id>0;
IF @ddl IS NULL THROW 56704,'Missing original signer permissions.',1;
EXEC sys.sp_executesql @ddl;
EXEC('ADD SIGNATURE TO clauth.ReadDirectorReportOptions BY CERTIFICATE CL_D17_2 WITH PASSWORD='''+@pwd+'''');
EXEC('ADD SIGNATURE TO clauth.SearchDirectorEmployees BY CERTIFICATE CL_D17_2 WITH PASSWORD='''+@pwd+'''');
EXEC('ADD SIGNATURE TO clauth.SetDirectorPersonnel BY CERTIFICATE CL_D17_2 WITH PASSWORD='''+@pwd+'''');
ALTER CERTIFICATE CL_D17_2 REMOVE PRIVATE KEY;
GO

DECLARE @id uniqueidentifier=(SELECT AccountId FROM clauth.DirectorDesignation);
IF (SELECT COUNT(*) FROM clauth.DirectorScope(@id))<>45 THROW 56705,'Missing scope.',1;
IF EXISTS(SELECT 1 FROM clauth.DirectorScope(NEWID())) THROW 56706,'Unknown account.',1;
PRINT 'Director scope, unknown actor checks passed';
INSERT clauth.SchemaMigration VALUES('017-schoolwide-director',0xDB2B599D26282E2CD313184681EF3E570D9AB7D81CB373572D6353B6CA611735,SYSUTCDATETIME());
