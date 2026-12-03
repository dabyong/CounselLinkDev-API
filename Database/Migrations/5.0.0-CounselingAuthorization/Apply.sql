:ON ERROR EXIT
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;

IF DB_NAME() <> N'CounselLink_Phase5D_Test'
   OR ISNULL(CONVERT(sysname,SERVERPROPERTY('InstanceName')),N'') <> N'SQLEXPRESS'
   OR ISNULL(CONVERT(int,SERVERPROPERTY('ProductMajorVersion')),0) <> 15
   OR ISNULL(CONVERT(int,SERVERPROPERTY('EngineEdition')),0) <> 4
   OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'') <> N'Shared memory'
   OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('auth_scheme')),N'') NOT IN (N'NTLM',N'KERBEROS',N'NEGOTIATE')
   OR NOT EXISTS (SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150)
   OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0
        AND name=N'CounselLink_Phase5D_Test.Phase1.Reconstruction'
        AND CONVERT(nvarchar(36),value)=N'f8da732a-643d-4ee5-8f1b-5667003e53bf')
    THROW 56400,'Counseling authorization migration target refused.',1;

BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'CounselLink.Phase5D.AuthorizationMigration',
     @LockOwner='Transaction',@LockMode='Exclusive',@LockTimeout=8000;
IF @lock < 0 THROW 56401,'Could not lock the counseling migration.',1;

IF SCHEMA_ID(N'clauth') IS NULL EXEC(N'CREATE SCHEMA clauth AUTHORIZATION dbo');
IF OBJECT_ID(N'clauth.SchemaMigration',N'U') IS NULL
    CREATE TABLE clauth.SchemaMigration (
        VersionKey varchar(48) NOT NULL CONSTRAINT PK_clauth_SchemaMigration PRIMARY KEY,
        ScriptSha256 binary(32) NOT NULL,
        AppliedUtc datetime2(3) NOT NULL
    );

IF NOT EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='001-counseling-authorization')
BEGIN
    IF EXISTS (SELECT 1 FROM dbo.CONST_AppointmentStatus WHERE AppointmentStatusID=6 OR AppointmentStatus='Cancelled')
        THROW 56402,'The approved cancellation status conflicts with the catalog.',1;
    INSERT dbo.CONST_AppointmentStatus(AppointmentStatusID,AppointmentStatus) VALUES(6,'Cancelled');

    CREATE TABLE clauth.AppointmentCancellation (
        AppointmentID int NOT NULL CONSTRAINT PK_clauth_AppointmentCancellation PRIMARY KEY,
        AccountID uniqueidentifier NOT NULL,
        StudentID varchar(7) COLLATE Latin1_General_100_BIN2 NOT NULL,
        CancelledUtc datetime2(3) NOT NULL
    );

    CREATE TABLE clauth.PermissionGrant (
        GrantID bigint IDENTITY NOT NULL CONSTRAINT PK_clauth_PermissionGrant PRIMARY KEY,
        AccountID uniqueidentifier NOT NULL,
        Capability varchar(48) COLLATE Latin1_General_100_BIN2 NOT NULL,
        SchoolYearStart int NOT NULL,
        DepartmentCode varchar(32) COLLATE Latin1_General_100_BIN2 NOT NULL,
        GrantedUtc datetime2(3) NOT NULL,
        RevokedUtc datetime2(3) NULL,
        CONSTRAINT CK_clauth_PermissionGrant_Dates CHECK (RevokedUtc IS NULL OR RevokedUtc>=GrantedUtc)
    );
    CREATE UNIQUE INDEX UX_clauth_PermissionGrant_Active
        ON clauth.PermissionGrant(AccountID,Capability,SchoolYearStart,DepartmentCode) WHERE RevokedUtc IS NULL;

    CREATE TABLE clauth.SecurityAudit (
        AuditID bigint IDENTITY NOT NULL CONSTRAINT PK_clauth_SecurityAudit PRIMARY KEY,
        OccurredUtc datetime2(3) NOT NULL,
        CorrelationID uniqueidentifier NOT NULL,
        AccountID uniqueidentifier NULL,
        SessionID uniqueidentifier NULL,
        Operation varchar(96) NOT NULL,
        Decision varchar(24) NOT NULL
    );

    INSERT clauth.SchemaMigration VALUES('001-counseling-authorization',__PHASE5D_SCRIPT_SHA256__,SYSUTCDATETIME());
END;
GO

CREATE OR ALTER PROCEDURE clauth.CancelStudentAppointment
    @AppointmentID int, @AccountID uniqueidentifier, @StudentID varchar(7), @Message varchar(255) OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC dbo.spCL_LockScheduleKeys @AppointmentID, @IncludeDependents=1;

        DECLARE @Status int, @Type int, @Attendance int, @Parent int, @Initial int;
        SELECT @Status=AppointmentStatusID,@Type=AppointmentTypeID,@Attendance=AttendanceStatusID,
               @Parent=ParentAppointmentID,@Initial=InitialAppointmentID
        FROM dbo.Appointment WITH(UPDLOCK,HOLDLOCK)
        WHERE AppointmentID=@AppointmentID AND IDNumber COLLATE Latin1_General_100_BIN2=@StudentID;
        IF @Status IS NULL THROW 56404,'Appointment not found.',1;

        IF @Status=6 AND EXISTS (SELECT 1 FROM clauth.AppointmentCancellation WITH(UPDLOCK,HOLDLOCK)
                WHERE AppointmentID=@AppointmentID AND AccountID=@AccountID AND StudentID=@StudentID)
        BEGIN
            SET @Message='Appointment and related records deleted successfully.';
            COMMIT TRANSACTION;
            RETURN;
        END;

        IF @Status<>1 OR ISNULL(@Type,0)<>1 OR @Attendance<>1 OR @Parent IS NOT NULL OR @Initial IS NOT NULL
            THROW 56405,'This appointment is not eligible for student cancellation.',1;
        IF EXISTS (SELECT 1 FROM dbo.SessionFollowUp WITH(UPDLOCK,HOLDLOCK) WHERE FollowUpAppointmentID=@AppointmentID)
            THROW 56405,'This appointment is not eligible for student cancellation.',1;
        IF EXISTS (SELECT 1 FROM dbo.fnCL_ActiveV2Reservations(DATEADD(hour,8,SYSUTCDATETIME()))
                   WHERE AppointmentID=@AppointmentID)
            THROW 56406,'An active proposal prevents student cancellation.',1;

        INSERT clauth.AppointmentCancellation(AppointmentID,AccountID,StudentID,CancelledUtc)
        VALUES(@AppointmentID,@AccountID,@StudentID,SYSUTCDATETIME());
        UPDATE dbo.Appointment SET AppointmentStatusID=6 WHERE AppointmentID=@AppointmentID;
        -- The existing availability and reservation queries count only their active states.
        -- Retain legacy schedule and proposal rows for historical attribution.
        SET @Message='Appointment and related records deleted successfully.';
        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;
GO

CREATE OR ALTER TRIGGER dbo.TR_Appointment_CancelledTerminal
ON dbo.Appointment AFTER INSERT,UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted d JOIN inserted i ON i.AppointmentID=d.AppointmentID
        WHERE d.AppointmentStatusID=6 AND (i.AppointmentStatusID<>6 OR i.AttendanceStatusID<>d.AttendanceStatusID
              OR i.IDNumber COLLATE Latin1_General_100_BIN2<>d.IDNumber COLLATE Latin1_General_100_BIN2))
        THROW 56407,'The cancelled appointment is terminal.',1;

    IF EXISTS (SELECT 1 FROM inserted i WHERE i.AppointmentStatusID=6 AND NOT EXISTS (
        SELECT 1 FROM clauth.AppointmentCancellation c
        WHERE c.AppointmentID=i.AppointmentID AND c.StudentID=i.IDNumber COLLATE Latin1_General_100_BIN2))
        THROW 56407,'The cancelled appointment requires its cancellation record.',1;
END;
GO

ALTER PROCEDURE dbo.sp_GetAppointmentReportingSummary
    @StartDate date = NULL,
    @EndDate date = NULL,
    @EmployeeID varchar(7) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    IF @StartDate > @EndDate THROW 50001, 'The reporting end date must be on or after the start date.', 1;

    SELECT a.AppointmentID,a.AppointmentTypeID,a.AppointmentStatusID,a.AttendanceStatusID
    INTO #ReportingAppointments
    FROM dbo.Appointment a
    WHERE a.AppointmentStatusID<>6
      AND (@StartDate IS NULL OR a.AppointmentDate >= @StartDate)
      AND (@EndDate IS NULL OR a.AppointmentDate <= @EndDate)
      AND (@EmployeeID IS NULL OR a.EmployeeID = @EmployeeID);

    SELECT COUNT(CASE WHEN AppointmentStatusID IN (1,2,3,4) THEN 1 END) AS TotalAppointments,
           COUNT(CASE WHEN AppointmentStatusID=3 AND AttendanceStatusID=2 THEN 1 END) AS CompletedAppointments,
           COUNT(CASE WHEN AppointmentStatusID=3 AND AttendanceStatusID=3 THEN 1 END) AS NoShows
    FROM #ReportingAppointments;

    SELECT a.AppointmentTypeID,t.AppointmentType AS ModeOfCounseling,COUNT(*) AS TotalCompletedSessions
    FROM #ReportingAppointments a
    JOIN dbo.CONST_AppointmentType t ON t.AppointmentTypeID=a.AppointmentTypeID
    WHERE a.AppointmentStatusID=3 AND a.AttendanceStatusID=2
    GROUP BY a.AppointmentTypeID,t.AppointmentType
    ORDER BY a.AppointmentTypeID;

    SELECT t.ConcernType,COUNT(DISTINCT ac.AppointmentConcernID) AS FrequencyCount
    FROM #ReportingAppointments a
    JOIN dbo.AppointmentConcern ac ON ac.AppointmentID=a.AppointmentID
    JOIN dbo.CONST_ConcernType t ON t.ConcernTypeID=ac.ConcernTypeID
    WHERE a.AppointmentStatusID=3 AND a.AttendanceStatusID=2
    GROUP BY t.ConcernType
    ORDER BY FrequencyCount DESC,t.ConcernType;

    SELECT AppointmentStatusID,AttendanceStatusID,COUNT(*) AS AppointmentCount
    FROM #ReportingAppointments
    WHERE NOT ((AppointmentStatusID IN (1,2,4,5) AND AttendanceStatusID=1)
            OR (AppointmentStatusID=3 AND AttendanceStatusID IN (2,3)))
    GROUP BY AppointmentStatusID,AttendanceStatusID
    ORDER BY AppointmentStatusID,AttendanceStatusID;
END;
GO

COMMIT TRANSACTION;
GO
