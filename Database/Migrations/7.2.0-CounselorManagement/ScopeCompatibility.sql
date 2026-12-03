SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @status int;
EXEC @status=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @status<0 THROW 56420,'Scope lock unavailable.',1;
IF EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='004-effective-scope-clinical')
BEGIN
    IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='004-effective-scope-clinical' AND ScriptSha256=__HASH__)
        THROW 56420,'Scope compatibility receipt differs.',1;
    COMMIT;
    RETURN;
END;
EXEC(N'CREATE PROCEDURE clauth.CompleteClinicalAppointmentForEffectiveScope
    @AppointmentID int,
    @EmployeeID varchar(7),
    @RequestID uniqueidentifier,
    @FingerprintVersion tinyint,
    @RequestFingerprint binary(32),
    @SessionDate date,
    @SessionStartTime datetime,
    @SessionEndTime datetime,
    @SessionTypeID int,
    @GeneralNotes varchar(max),
    @Outcome varchar(12),
    @SpecialistReferralID int = NULL,
    @VerifiedAccountID uniqueidentifier,
    @VerifiedStudentID varchar(7),
    @ScopeYear date,
    @ScopeDepartment varchar(10),
    @ScopeProgram varchar(10),
    @ScopeGrade int,
    @ScopeAsOf date
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF @@TRANCOUNT <> 0 THROW 53505, ''Clinical completion must own its transaction.'', 1;
    IF @AppointmentID IS NULL OR @AppointmentID <= 0 OR NULLIF(RTRIM(@EmployeeID),'''') IS NULL
       OR @RequestID IS NULL OR @RequestID = ''00000000-0000-0000-0000-000000000000''
       OR @FingerprintVersion IS NULL OR @FingerprintVersion <> 1 OR @RequestFingerprint IS NULL
       OR @SessionDate IS NULL OR @SessionStartTime IS NULL OR @SessionEndTime IS NULL
       OR @SessionEndTime <= @SessionStartTime
       OR CONVERT(date,@SessionStartTime) <> @SessionDate OR CONVERT(date,@SessionEndTime) <> @SessionDate
       OR DATEPART(millisecond,@SessionStartTime) <> 0 OR DATEPART(millisecond,@SessionEndTime) <> 0
       OR NULLIF(LTRIM(RTRIM(@GeneralNotes)),'''') IS NULL
       OR @Outcome IS NULL OR @Outcome COLLATE Latin1_General_100_BIN2 NOT IN (''None'',''Monitoring'',''Follow-up'')
       OR (@SpecialistReferralID IS NOT NULL AND @SpecialistReferralID <> 1)
        THROW 53500, ''Invalid clinical input.'', 1;

    DECLARE @Student varchar(7), @Counselor varchar(7), @Grade int, @Program varchar(50),
        @Status int, @Attendance int, @SessionID int, @AssessmentID int,
        @PriorRequest uniqueidentifier, @PriorVersion tinyint, @PriorHash binary(32), @PriorActor varchar(7);

    BEGIN TRY
        BEGIN TRANSACTION;
        DECLARE @scopeLock int;
        EXEC @scopeLock=sys.sp_getapplock @Resource=''CounselLink.Director.EffectiveScope'',
            @LockMode=''Shared'',@LockOwner=''Transaction'',@LockTimeout=8000;
        IF @scopeLock<0 THROW 56420,''Effective scope unavailable.'',1;
        EXEC dbo.spCL_LockScheduleKeys @AppointmentID;

        SELECT @Student=a.IDNumber, @Counselor=RTRIM(c.EmployeeID), @Grade=a.GradeOrYearLevel,
               @Program=a.ProgramOrCourse, @Status=a.AppointmentStatusID, @Attendance=a.AttendanceStatusID
        FROM dbo.Appointment a JOIN dbo.Counselor c ON c.EmployeeID=a.EmployeeID
        WHERE a.AppointmentID=@AppointmentID;

        IF @Student IS NULL OR @Counselor COLLATE Latin1_General_100_BIN2 <> @EmployeeID COLLATE Latin1_General_100_BIN2
            THROW 53501, ''Clinical appointment not found.'', 1;

        -- Recheck live local authority before a new write or release of a clinical receipt.
        IF @VerifiedAccountID IS NULL OR @VerifiedStudentID IS NULL OR @ScopeYear IS NULL
           OR @ScopeAsOf IS NULL OR @ScopeAsOf<@ScopeYear OR @ScopeAsOf>=DATEADD(year,1,@ScopeYear)
           OR @ScopeDepartment IS NULL OR @Student COLLATE Latin1_General_100_BIN2 <> @VerifiedStudentID
           OR NOT EXISTS (SELECT 1 FROM dbo.Appointment a WITH(HOLDLOCK)
                         WHERE a.AppointmentID=@AppointmentID AND a.AppointmentDate>=@ScopeYear
                           AND a.AppointmentDate<DATEADD(year,1,@ScopeYear))
           OR NOT EXISTS (SELECT 1 FROM clauth.EffectiveCounselorScope(@ScopeAsOf) a
              WHERE a.EmployeeID=@EmployeeID AND a.SchoolYear=@ScopeYear AND a.Department=@ScopeDepartment
                AND (a.Program IS NULL OR a.Program=@ScopeProgram)
                AND (a.Grade IS NULL OR a.Grade=@ScopeGrade))
           OR NOT EXISTS (SELECT 1 FROM clauth.PermissionGrant p WITH(HOLDLOCK)
              WHERE p.AccountID=@VerifiedAccountID AND p.Capability=''clinical_completion''
                AND p.SchoolYearStart=YEAR(@ScopeYear) AND p.DepartmentCode=@ScopeDepartment
                AND p.GrantedUtc<=SYSUTCDATETIME() AND p.RevokedUtc IS NULL)
            THROW 53501, ''Clinical appointment not found.'', 1;

        SELECT @PriorRequest=RequestID, @PriorVersion=FingerprintVersion, @PriorHash=RequestFingerprint,
               @PriorActor=EmployeeID, @SessionID=SessionID, @AssessmentID=AssessmentID
        FROM dbo.ClinicalCompletionRequest WHERE AppointmentID=@AppointmentID;

        IF @PriorRequest IS NOT NULL
        BEGIN
            IF @PriorActor COLLATE Latin1_General_100_BIN2 <> @Counselor COLLATE Latin1_General_100_BIN2
               OR @Status<>3 OR @Attendance<>2
               OR NOT EXISTS (
                    SELECT 1 FROM dbo.CounselingSession s JOIN dbo.StudentAssessment x ON x.SessionID=s.SessionID
                    WHERE s.SessionID=@SessionID AND x.AssessmentID=@AssessmentID
                      AND s.AppointmentID=@AppointmentID AND s.IDNumber=@Student AND s.EmployeeID=@Counselor)
                THROW 53501, ''Clinical appointment not found.'', 1;
            IF @PriorRequest <> @RequestID THROW 53502, ''Appointment completion conflicts.'', 1;
            IF @PriorVersion <> @FingerprintVersion OR @PriorHash <> @RequestFingerprint
                THROW 53503, ''Clinical request payload conflicts.'', 1;
        END
        ELSE
        BEGIN
            IF @Attendance=3 THROW 53348, ''Clinical session conflicts with No-Show.'', 1;
            IF @Status<>2 OR @Attendance<>1 THROW 53502, ''Appointment completion conflicts.'', 1;
            IF EXISTS (SELECT 1 FROM dbo.CounselingSession WHERE AppointmentID=@AppointmentID)
                THROW 53504, ''Counseling session already exists.'', 1;
            IF @SessionTypeID IS NULL OR @SessionTypeID <> CASE @Outcome WHEN ''Follow-up'' THEN 2 ELSE 1 END
               OR NOT EXISTS (SELECT 1 FROM dbo.CONST_SessionType WHERE SessionTypeID=@SessionTypeID)
               OR (@SpecialistReferralID IS NOT NULL AND NOT EXISTS (
                   SELECT 1 FROM dbo.CONST_SpecialistReferral WHERE SpecialistReferralID=@SpecialistReferralID))
                THROW 53500, ''Invalid clinical reference.'', 1;

            UPDATE dbo.Appointment SET AppointmentStatusID=3, AttendanceStatusID=2
            WHERE AppointmentID=@AppointmentID AND AppointmentStatusID=2 AND AttendanceStatusID=1;
            IF @@ROWCOUNT<>1 THROW 53502, ''Appointment completion conflicts.'', 1;

            DECLARE @NowPh datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME());
            EXEC dbo.spCL_CloseInactiveV2 @AppointmentID,@NowPh;

            INSERT dbo.CounselingSession (
                AppointmentID, IDNumber, GradeOrYearLevel, EmployeeID, ProgramOrCourse, AppointmentStatusID,
                SessionDate, SessionTypeID, GeneralNotes, SessionStartTime, SessionEndTime)
            VALUES (@AppointmentID,@Student,@Grade,@Counselor,@Program,3,
                @SessionStartTime,@SessionTypeID,@GeneralNotes,@SessionStartTime,@SessionEndTime);
            SET @SessionID=CONVERT(int,SCOPE_IDENTITY());

            INSERT dbo.StudentAssessment (SessionID,ProgressNotes,IsFollowUpNeeded,IsForMonitoring,SpecialistReferralID)
            VALUES (@SessionID,CASE @Outcome WHEN ''Follow-up'' THEN ''Flagged for follow-up counseling''
                    WHEN ''Monitoring'' THEN ''Flagged for monitoring'' ELSE ''Session documented'' END,
                    CASE WHEN @Outcome=''Follow-up'' THEN 1 ELSE 0 END,
                    CASE WHEN @Outcome=''Monitoring'' THEN 1 ELSE 0 END,@SpecialistReferralID);
            SET @AssessmentID=CONVERT(int,SCOPE_IDENTITY());

            INSERT dbo.ClinicalCompletionRequest (AppointmentID,RequestID,EmployeeID,FingerprintVersion,
                RequestFingerprint,SessionID,AssessmentID,CommittedAtUtc)
            VALUES (@AppointmentID,@RequestID,@Counselor,@FingerprintVersion,
                @RequestFingerprint,@SessionID,@AssessmentID,SYSUTCDATETIME());
        END;

        COMMIT TRANSACTION;
        SELECT @AppointmentID AS AppointmentID,@RequestID AS RequestID,
            @SessionID AS SessionID,@AssessmentID AS AssessmentID;
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH;
END;
');
INSERT clauth.SchemaMigration VALUES('004-effective-scope-clinical',__HASH__,SYSUTCDATETIME());
COMMIT;
