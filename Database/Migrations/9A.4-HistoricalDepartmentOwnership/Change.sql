:ON ERROR EXIT
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
:r .\Target.sql
IF @@TRANCOUNT<>0 THROW 56220,'R1B requires its own transaction.',1;
DECLARE @direction varchar(12)='$(Direction)', @lock int,@module nvarchar(max);
IF @direction NOT IN ('Apply','Rollback') THROW 56220,'Invalid R1B migration direction.',1;

BEGIN TRANSACTION;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @lock<0 THROW 56220,'Effective scope lock unavailable for R1B.',1;
:r .\Expected.sql
DECLARE @state varchar(12)=CASE WHEN @direction='Apply' THEN 'Baseline' ELSE 'Applied' END;
:r .\VerifyState.sql
IF @direction='Apply'
BEGIN
    SET @module=REPLACE(N'ALTER TABLE clauth.AppointmentScopeEvidence ADD
    HistoricalCounselingDepartment varchar(10) NULL,
    OwnershipEstablishedUtc datetime2(3) NULL,
    OwnershipResponsibilityId bigint NULL,
    OwnershipSource varchar(20) NULL;

ALTER TABLE clauth.AppointmentScopeEvidence WITH CHECK ADD
    CONSTRAINT FK_CLHistoricalOwnership_Responsibility FOREIGN KEY(OwnershipResponsibilityId)
       REFERENCES clauth.ResponsibilityPeriod(Id),
    CONSTRAINT CK_CLHistoricalOwnership_Evidence CHECK (
        (HistoricalCounselingDepartment IS NULL AND OwnershipEstablishedUtc IS NULL
           AND OwnershipResponsibilityId IS NULL AND OwnershipSource IS NULL)
        OR (HistoricalCounselingDepartment IS NOT NULL AND OwnershipEstablishedUtc IS NOT NULL
           AND OwnershipResponsibilityId IS NOT NULL AND OwnershipSource IS NOT NULL
           AND OwnershipEstablishedUtc>=RecordedUtc
           AND ((OwnershipSource=''assigned_booking'' AND Source IN (''student_booking'',''student_draft_submit''))
              OR (OwnershipSource=''intake_allocation'' AND Source=''student_intake''))));',CHAR(13),'');
    EXEC sys.sp_executesql @module;
    SET @module=REPLACE(N'CREATE FUNCTION clauth.HistoricalResponsibilityAtEstablishment
(
    @Employee varchar(7), @EnrollmentDepartment varchar(10),
    @Year date, @Program varchar(10), @Grade int,
    @EstablishedDay date, @ServiceDay date
)
RETURNS TABLE
AS RETURN
(
    SELECT MIN(c.Id) AS ResponsibilityId, MIN(c.Department) AS CounselingDepartment
    FROM (
        SELECT DISTINCT r.Id,r.Department
        FROM clauth.EffectiveCounselorScope(@EstablishedDay) r
        JOIN clauth.EffectiveCounselorScope(@ServiceDay) s
          ON s.Id=r.Id AND s.EmployeeId=r.EmployeeId AND s.Department=r.Department AND s.CanBook=1
        WHERE r.EmployeeId=@Employee AND r.CanBook=1
          AND r.Department=@EnrollmentDepartment AND r.SchoolYear=@Year
          AND (r.Program IS NULL OR r.Program=@Program)
          AND (r.Grade IS NULL OR r.Grade=@Grade)
    ) c
    HAVING COUNT_BIG(*)=1
);',CHAR(13),'');
    EXEC sys.sp_executesql @module;
    SET @module=REPLACE(N'ALTER PROCEDURE clauth.RecordAssignedAppointmentScope
    @Appointment int,@Account uniqueidentifier,@Student varchar(7),@EnrollmentId int,
    @Year date,@Department varchar(10),@Program varchar(10),@Grade int,@Source varchar(24)
AS
BEGIN
    SET NOCOUNT ON;
    SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON;
    SET CONCAT_NULL_YIELDS_NULL ON; SET NUMERIC_ROUNDABORT OFF;
    IF @@TRANCOUNT=0 OR APPLOCK_MODE(''public'',''CounselLink.Director.EffectiveScope'',''Transaction'')
        NOT IN (''Shared'',''Exclusive'')
        THROW 56481,''Appointment scope transaction required.'',1;
    IF @Source IS NULL OR @Source NOT IN (''student_booking'',''student_draft_submit'')
        THROW 56481,''Appointment scope source refused.'',1;
    DECLARE @recordedUtc datetime2(3)=SYSUTCDATETIME();
    DECLARE @establishedDay date=CONVERT(date,DATEADD(hour,8,@recordedUtc));
    INSERT clauth.AppointmentScopeEvidence(AppointmentId,StudentId,StudentAccount,EnrollmentId,SchoolYear,
        Department,Program,Grade,OriginalEmployeeId,OriginalDate,OriginalStart,OriginalEnd,IntakeRequestId,Source,RecordedUtc,
        HistoricalCounselingDepartment,OwnershipEstablishedUtc,OwnershipResponsibilityId,OwnershipSource)
    SELECT a.AppointmentID,a.IDNumber,@Account,@EnrollmentId,@Year,@Department,@Program,@Grade,
        a.EmployeeID,a.AppointmentDate,a.StartTime,a.EndTime,NULL,@Source,@recordedUtc,
        ownership.CounselingDepartment,CASE WHEN ownership.ResponsibilityId IS NOT NULL THEN @recordedUtc END,
        ownership.ResponsibilityId,CASE WHEN ownership.ResponsibilityId IS NOT NULL THEN ''assigned_booking'' END
    FROM dbo.Appointment a
    OUTER APPLY clauth.HistoricalResponsibilityAtEstablishment(
        a.EmployeeID,@Department,@Year,@Program,@Grade,@establishedDay,a.AppointmentDate) ownership
    WHERE a.AppointmentID=@Appointment AND a.IDNumber=@Student AND a.AppointmentTypeID=1
      AND a.AppointmentStatusID=1 AND a.AppointmentDate IS NOT NULL AND a.StartTime<a.EndTime;
END;',CHAR(13),'');
    EXEC sys.sp_executesql @module;
    SET @module=REPLACE(N'ALTER PROCEDURE clauth.SetRequestedAppointmentOwner
    @AppointmentId int,@Owner varchar(7),@Target varchar(7),@Account uniqueidentifier,@RequestId uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Day date;
    IF @@TRANCOUNT=0 OR APPLOCK_MODE(''public'',''CounselLink.Director.EffectiveScope'',''Transaction'')<>''Exclusive''
        OR APPLOCK_MODE(''public'',CONCAT(''CLRescheduleV2:'',@AppointmentId),''Transaction'')<>''Exclusive''
        THROW 56481,''Appointment ownership transaction required.'',1;
    SELECT @Day=AppointmentDate FROM dbo.Appointment WITH(UPDLOCK,HOLDLOCK) WHERE AppointmentID=@AppointmentId;
    IF @Day IS NULL OR @Target IS NULL
       OR APPLOCK_MODE(''public'',CONCAT(''CLSlot:'',@Target,'':'',CONVERT(char(10),@Day,23)),''Transaction'')<>''Exclusive''
       OR (@Owner IS NOT NULL AND
        APPLOCK_MODE(''public'',CONCAT(''CLSlot:'',@Owner,'':'',CONVERT(char(10),@Day,23)),''Transaction'')<>''Exclusive'')
        THROW 56481,''Appointment ownership day locks required.'',1;
    UPDATE dbo.Appointment SET EmployeeID=@Target
    WHERE AppointmentID=@AppointmentId AND (EmployeeID=@Owner OR EmployeeID IS NULL AND @Owner IS NULL)
      AND AppointmentStatusID=1 AND AttendanceStatusID=1;
    IF @@ROWCOUNT<>1 THROW 56432,''Appointment ownership changed.'',1;
    DECLARE @occurredUtc datetime2(3)=SYSUTCDATETIME();
    INSERT clauth.AppointmentOwnerEvent(AppointmentId,AccountId,RequestId,PreviousOwner,NewOwner,OccurredUtc)
    VALUES(@AppointmentId,@Account,@RequestId,@Owner,@Target,@occurredUtc);

    IF @Owner IS NULL
    BEGIN
        DECLARE @establishedDay date=CONVERT(date,DATEADD(hour,8,@occurredUtc));
        UPDATE e SET HistoricalCounselingDepartment=ownership.CounselingDepartment,
                     OwnershipEstablishedUtc=@occurredUtc,
                     OwnershipResponsibilityId=ownership.ResponsibilityId,
                     OwnershipSource=''intake_allocation''
        FROM clauth.AppointmentScopeEvidence e
        CROSS APPLY clauth.HistoricalResponsibilityAtEstablishment(
            @Target,e.Department,e.SchoolYear,e.Program,e.Grade,@establishedDay,@Day) ownership
        WHERE e.AppointmentId=@AppointmentId AND e.Source=''student_intake''
          AND e.HistoricalCounselingDepartment IS NULL;
    END;
END;',CHAR(13),'');
    EXEC sys.sp_executesql @module;
    SET @module=REPLACE(N'
/* ============================================
   STEP 9A: COMPLETED APPOINTMENTS REPORT
   Completed = 3
   ============================================ */

ALTER PROCEDURE [dbo].[sp_GenerateMonthlyReport_CompletedAppointments]
    @SchoolYearStart INT,
    @ReportMonth     INT = NULL,
    @EmployeeID      VARCHAR(7) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    IF @ReportMonth IS NOT NULL
       AND (@ReportMonth < 1 OR @ReportMonth > 12)
        THROW 50001, ''Invalid ReportMonth.'', 1;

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
        e.HistoricalCounselingDepartment AS DepartmentID,
        c.EmployeeID,
        CONCAT(c.FirstName, '' '', c.LastName) AS CounselorName,
        COUNT(DISTINCT a.AppointmentID)
            AS TotalCompletedAppointments
    FROM dbo.Appointment a
    LEFT JOIN dbo.Counselor c
        ON c.EmployeeID = a.EmployeeID
    LEFT JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId = a.AppointmentID
    WHERE a.AppointmentDate >= @StartDate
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
        e.HistoricalCounselingDepartment,
        c.EmployeeID,
        c.FirstName,
        c.LastName
    ORDER BY
        ReportYear,
        ReportMonthNumber,
        DepartmentID,
        CounselorName;
END;
',CHAR(13),'');
    EXEC sys.sp_executesql @module;
    SET @module=REPLACE(N'CREATE TRIGGER clauth.TR_AppointmentScopeEvidence_HistoricalOwnership
ON clauth.AppointmentScopeEvidence
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT UPDATE(HistoricalCounselingDepartment) AND NOT UPDATE(OwnershipEstablishedUtc)
       AND NOT UPDATE(OwnershipResponsibilityId) AND NOT UPDATE(OwnershipSource)
        RETURN;

    IF EXISTS (
        SELECT 1
        FROM deleted d LEFT JOIN inserted i ON i.AppointmentId=d.AppointmentId
        WHERE d.HistoricalCounselingDepartment IS NOT NULL
          AND EXISTS (SELECT d.HistoricalCounselingDepartment,d.OwnershipEstablishedUtc,
                             d.OwnershipResponsibilityId,d.OwnershipSource
                      EXCEPT
                      SELECT i.HistoricalCounselingDepartment,i.OwnershipEstablishedUtc,
                             i.OwnershipResponsibilityId,i.OwnershipSource)
    )
        THROW 56224,''Established historical counseling ownership is immutable.'',1;
END;',CHAR(13),'');
    EXEC sys.sp_executesql @module;
    INSERT clauth.SchemaMigration VALUES(@r1bVersion,@r1bReceipt,SYSUTCDATETIME());
END
ELSE
BEGIN
    SET @module=N'IF EXISTS (SELECT 1 FROM clauth.AppointmentScopeEvidence WITH (TABLOCKX,HOLDLOCK)
                              WHERE HistoricalCounselingDepartment IS NOT NULL)
      THROW 56225,''R1B rollback refused after historical ownership was established. Preserve the evidence and recover forward.'',1;';
    EXEC sys.sp_executesql @module;
    DROP TRIGGER clauth.TR_AppointmentScopeEvidence_HistoricalOwnership;
    SET @module=REPLACE(N'ALTER PROCEDURE clauth.RecordAssignedAppointmentScope
    @Appointment int,@Account uniqueidentifier,@Student varchar(7),@EnrollmentId int,
    @Year date,@Department varchar(10),@Program varchar(10),@Grade int,@Source varchar(24)
AS
BEGIN
    SET NOCOUNT ON;
    SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON;
    SET CONCAT_NULL_YIELDS_NULL ON; SET NUMERIC_ROUNDABORT OFF;
    IF @@TRANCOUNT=0 OR APPLOCK_MODE(''public'',''CounselLink.Director.EffectiveScope'',''Transaction'')
        NOT IN (''Shared'',''Exclusive'')
        THROW 56481,''Appointment scope transaction required.'',1;
    IF @Source IS NULL OR @Source NOT IN (''student_booking'',''student_draft_submit'')
        THROW 56481,''Appointment scope source refused.'',1;
    INSERT clauth.AppointmentScopeEvidence(AppointmentId,StudentId,StudentAccount,EnrollmentId,SchoolYear,
        Department,Program,Grade,OriginalEmployeeId,OriginalDate,OriginalStart,OriginalEnd,IntakeRequestId,Source,RecordedUtc)
    SELECT a.AppointmentID,a.IDNumber,@Account,@EnrollmentId,@Year,@Department,@Program,@Grade,
        a.EmployeeID,a.AppointmentDate,a.StartTime,a.EndTime,NULL,@Source,SYSUTCDATETIME()
    FROM dbo.Appointment a
    WHERE a.AppointmentID=@Appointment AND a.IDNumber=@Student AND a.AppointmentTypeID=1
      AND a.AppointmentStatusID=1 AND a.AppointmentDate IS NOT NULL AND a.StartTime<a.EndTime;
END;',CHAR(13),'');
    EXEC sys.sp_executesql @module;
    SET @module=REPLACE(N'ALTER PROCEDURE clauth.SetRequestedAppointmentOwner
    @AppointmentId int,@Owner varchar(7),@Target varchar(7),@Account uniqueidentifier,@RequestId uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Day date;
    IF @@TRANCOUNT=0 OR APPLOCK_MODE(''public'',''CounselLink.Director.EffectiveScope'',''Transaction'')<>''Exclusive''
        OR APPLOCK_MODE(''public'',CONCAT(''CLRescheduleV2:'',@AppointmentId),''Transaction'')<>''Exclusive''
        THROW 56481,''Appointment ownership transaction required.'',1;
    SELECT @Day=AppointmentDate FROM dbo.Appointment WITH(UPDLOCK,HOLDLOCK) WHERE AppointmentID=@AppointmentId;
    IF @Day IS NULL OR @Target IS NULL
       OR APPLOCK_MODE(''public'',CONCAT(''CLSlot:'',@Target,'':'',CONVERT(char(10),@Day,23)),''Transaction'')<>''Exclusive''
       OR (@Owner IS NOT NULL AND
        APPLOCK_MODE(''public'',CONCAT(''CLSlot:'',@Owner,'':'',CONVERT(char(10),@Day,23)),''Transaction'')<>''Exclusive'')
        THROW 56481,''Appointment ownership day locks required.'',1;
    UPDATE dbo.Appointment SET EmployeeID=@Target
    WHERE AppointmentID=@AppointmentId AND (EmployeeID=@Owner OR EmployeeID IS NULL AND @Owner IS NULL)
      AND AppointmentStatusID=1 AND AttendanceStatusID=1;
    IF @@ROWCOUNT<>1 THROW 56432,''Appointment ownership changed.'',1;
    INSERT clauth.AppointmentOwnerEvent(AppointmentId,AccountId,RequestId,PreviousOwner,NewOwner,OccurredUtc)
    VALUES(@AppointmentId,@Account,@RequestId,@Owner,@Target,SYSUTCDATETIME());
END;',CHAR(13),'');
    EXEC sys.sp_executesql @module;
    SET @module=REPLACE(N'
/* ============================================
   STEP 9A: COMPLETED APPOINTMENTS REPORT
   Completed = 3
   ============================================ */

ALTER PROCEDURE [dbo].[sp_GenerateMonthlyReport_CompletedAppointments]
    @SchoolYearStart INT,
    @ReportMonth     INT = NULL,
    @EmployeeID      VARCHAR(7) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    IF @ReportMonth IS NOT NULL
       AND (@ReportMonth < 1 OR @ReportMonth > 12)
        THROW 50001, ''Invalid ReportMonth.'', 1;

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
        CONCAT(c.FirstName, '' '', c.LastName) AS CounselorName,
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
    WHERE a.AppointmentDate >= @StartDate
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
END;
',CHAR(13),'');
    EXEC sys.sp_executesql @module;
    DROP FUNCTION clauth.HistoricalResponsibilityAtEstablishment;
    SET @module=N'ALTER TABLE clauth.AppointmentScopeEvidence DROP CONSTRAINT
          FK_CLHistoricalOwnership_Responsibility, CK_CLHistoricalOwnership_Evidence;
        ALTER TABLE clauth.AppointmentScopeEvidence DROP COLUMN
          HistoricalCounselingDepartment, OwnershipEstablishedUtc, OwnershipResponsibilityId, OwnershipSource;';
    EXEC sys.sp_executesql @module;
    DELETE clauth.SchemaMigration WHERE VersionKey=@r1bVersion AND ScriptSha256=@r1bReceipt;
END;
GO
-- Recheck the installed catalog before committing the transaction opened above.
:r .\Expected.sql
DECLARE @state varchar(12)=CASE WHEN '$(Direction)'='Apply' THEN 'Applied' ELSE 'Baseline' END;
:r .\VerifyState.sql
COMMIT TRANSACTION;
SELECT @state AS VerifiedState,CONVERT(varchar(64),@r1bReceipt,2) AS PackageSha256;
