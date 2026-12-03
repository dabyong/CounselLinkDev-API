CREATE PROCEDURE clauth.RecordAssignedAppointmentScope
    @Appointment int,@Account uniqueidentifier,@Student varchar(7),@EnrollmentId int,
    @Year date,@Department varchar(10),@Program varchar(10),@Grade int,@Source varchar(24)
AS
BEGIN
    SET NOCOUNT ON;
    SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON;
    SET CONCAT_NULL_YIELDS_NULL ON; SET NUMERIC_ROUNDABORT OFF;
    IF @@TRANCOUNT=0 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction')
        NOT IN ('Shared','Exclusive')
        THROW 56481,'Appointment scope transaction required.',1;
    IF @Source IS NULL OR @Source NOT IN ('student_booking','student_draft_submit')
        THROW 56481,'Appointment scope source refused.',1;
    INSERT clauth.AppointmentScopeEvidence(AppointmentId,StudentId,StudentAccount,EnrollmentId,SchoolYear,
        Department,Program,Grade,OriginalEmployeeId,OriginalDate,OriginalStart,OriginalEnd,IntakeRequestId,Source,RecordedUtc)
    SELECT a.AppointmentID,a.IDNumber,@Account,@EnrollmentId,@Year,@Department,@Program,@Grade,
        a.EmployeeID,a.AppointmentDate,a.StartTime,a.EndTime,NULL,@Source,SYSUTCDATETIME()
    FROM dbo.Appointment a
    WHERE a.AppointmentID=@Appointment AND a.IDNumber=@Student AND a.AppointmentTypeID=1
      AND a.AppointmentStatusID=1 AND a.AppointmentDate IS NOT NULL AND a.StartTime<a.EndTime;
END;
GO
CREATE PROCEDURE clauth.OpenStudentIntake
    @Account uniqueidentifier,@Student varchar(7),@EnrollmentId int,@Year date,@Department varchar(10),
    @Program varchar(10),@Grade int,@RequestId uniqueidentifier,@Day date,@Start time(0),@End time(0)
AS
BEGIN
    SET NOCOUNT ON;
    SET ANSI_PADDING ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON;
    SET CONCAT_NULL_YIELDS_NULL ON; SET NUMERIC_ROUNDABORT OFF;
    IF @@TRANCOUNT=0 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction')
        NOT IN ('Shared','Exclusive') THROW 56481,'Intake scope transaction required.',1;
    IF @Account IS NULL OR @RequestId IS NULL OR @RequestId='00000000-0000-0000-0000-000000000000'
       OR @Day IS NULL OR @Year IS NULL OR @Day<@Year OR @Day>=DATEADD(year,1,@Year)
       OR @Start IS NULL OR @End IS NULL OR @Start>=@End OR DATEDIFF(second,@Start,@End)>7200
       OR NOT EXISTS(SELECT 1 FROM clauth.ScheduleOfficeAllows(@Day,@Start,@End))
        THROW 56481,'Intake selection refused.',1;

    DECLARE @AppointmentId int,@OriginalDate date,@OriginalStart time(0),@OriginalEnd time(0);
    SELECT @AppointmentId=AppointmentId,@OriginalDate=OriginalDate,@OriginalStart=OriginalStart,@OriginalEnd=OriginalEnd
    FROM clauth.AppointmentScopeEvidence WITH(UPDLOCK,HOLDLOCK)
    WHERE StudentAccount=@Account AND IntakeRequestId=@RequestId;

    IF @AppointmentId IS NOT NULL
    BEGIN
        SELECT @AppointmentId AS AppointmentId,CONVERT(bit,IIF(
            @OriginalDate=@Day AND @OriginalStart=@Start AND @OriginalEnd=@End,0,1)) AS Conflict;
        RETURN;
    END;

    INSERT dbo.Appointment(IDNumber,GradeOrYearLevel,ProgramOrCourse,AppointmentDate,AppointmentTime,
        StartTime,EndTime,AppointmentTypeID,AppointmentStatusID,AttendanceStatusID)
    VALUES(@Student,@Grade,@Program,@Day,@Start,@Start,@End,1,1,1);
    SET @AppointmentId=CONVERT(int,SCOPE_IDENTITY());
    INSERT clauth.AppointmentScopeEvidence(AppointmentId,StudentId,StudentAccount,EnrollmentId,SchoolYear,
        Department,Program,Grade,OriginalEmployeeId,OriginalDate,OriginalStart,OriginalEnd,IntakeRequestId,Source,RecordedUtc)
    VALUES(@AppointmentId,@Student,@Account,@EnrollmentId,@Year,@Department,@Program,@Grade,NULL,
        @Day,@Start,@End,@RequestId,'student_intake',SYSUTCDATETIME());
    SELECT @AppointmentId AS AppointmentId,CONVERT(bit,0) AS Conflict;
END;
GO
CREATE PROCEDURE clauth.SetRequestedAppointmentOwner
    @AppointmentId int,@Owner varchar(7),@Target varchar(7),@Account uniqueidentifier,@RequestId uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Day date;
    IF @@TRANCOUNT=0 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction')<>'Exclusive'
        OR APPLOCK_MODE('public',CONCAT('CLRescheduleV2:',@AppointmentId),'Transaction')<>'Exclusive'
        THROW 56481,'Appointment ownership transaction required.',1;
    SELECT @Day=AppointmentDate FROM dbo.Appointment WITH(UPDLOCK,HOLDLOCK) WHERE AppointmentID=@AppointmentId;
    IF @Day IS NULL OR @Target IS NULL
       OR APPLOCK_MODE('public',CONCAT('CLSlot:',@Target,':',CONVERT(char(10),@Day,23)),'Transaction')<>'Exclusive'
       OR (@Owner IS NOT NULL AND
        APPLOCK_MODE('public',CONCAT('CLSlot:',@Owner,':',CONVERT(char(10),@Day,23)),'Transaction')<>'Exclusive')
        THROW 56481,'Appointment ownership day locks required.',1;
    UPDATE dbo.Appointment SET EmployeeID=@Target
    WHERE AppointmentID=@AppointmentId AND (EmployeeID=@Owner OR EmployeeID IS NULL AND @Owner IS NULL)
      AND AppointmentStatusID=1 AND AttendanceStatusID=1;
    IF @@ROWCOUNT<>1 THROW 56432,'Appointment ownership changed.',1;
    INSERT clauth.AppointmentOwnerEvent(AppointmentId,AccountId,RequestId,PreviousOwner,NewOwner,OccurredUtc)
    VALUES(@AppointmentId,@Account,@RequestId,@Owner,@Target,SYSUTCDATETIME());
END;
