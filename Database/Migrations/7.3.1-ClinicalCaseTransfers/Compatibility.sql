IF HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_ApproveReschedule')))<>0x943db567ccf8eb831992b2a780b2c700b427c4374b09e7e7fde8dd3e5475cd45
    THROW 56438,'Accepted definition differs for spCL_FollowUp_ApproveReschedule.',1;
EXEC(N'/* Shared, internal schedule move: locks follow-up, then temporarily makes it
   non-booking inside the same transaction before calling existing validator.
   The uncommitted intermediate state is never exposed to normal readers. */
ALTER PROCEDURE dbo.spCL_FollowUp_ApproveReschedule
 @RequestID INT,@EmployeeID VARCHAR(7),@DecisionNote VARCHAR(MAX)=NULL
AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 BEGIN TRY
  BEGIN TRANSACTION;
   DECLARE @LockStart datetime2(0), @LockEnd datetime2(0), @LockFollowUp int,
           @LockDate date, @OldLockDate date, @OldDate date;
   SELECT @LockFollowUp=f.FollowUpID, @LockStart=r.RequestedStartAt,
          @LockEnd=r.RequestedEndAt, @OldLockDate=CONVERT(date,f.ScheduledStartAt)
   FROM dbo.FollowUpRescheduleRequest r WITH (READCOMMITTEDLOCK)
   JOIN dbo.SessionFollowUp f WITH (READCOMMITTEDLOCK) ON f.FollowUpID=r.FollowUpID
   WHERE r.RequestID=@RequestID AND r.RequestStatus=''Pending'' AND r.RequestedBy=''Student'';
   SET @LockDate=CONVERT(date,@LockStart);
   IF @EmployeeID IS NOT NULL AND @LockDate IS NOT NULL
       EXEC dbo.spCL_LockCounselorDays @EmployeeID, @LockDate, @OldLockDate;
  DECLARE @FollowUpID INT,@Start DATETIME2(0),@Finish DATETIME2(0),@Student VARCHAR(7),
          @BookingDate DATE,@BookingStart TIME(0),@BookingEnd TIME(0);
  SELECT @FollowUpID=r.FollowUpID,@Start=r.RequestedStartAt,@Finish=r.RequestedEndAt
  FROM dbo.FollowUpRescheduleRequest r WITH (READCOMMITTEDLOCK)
  WHERE r.RequestID=@RequestID AND r.RequestStatus=''Pending'' AND r.RequestedBy=''Student'';
  IF @FollowUpID IS NULL THROW 52230,''Pending student reschedule request not found.'',1;
  SELECT @Student=cs.IDNumber, @OldDate=CONVERT(date,f.ScheduledStartAt)
  FROM dbo.SessionFollowUp f WITH(UPDLOCK,HOLDLOCK)
  JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID
  JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
  WHERE f.FollowUpID=@FollowUpID AND f.FollowUpStatus=''Pending'' AND COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID)=@EmployeeID;
  IF @Student IS NULL THROW 52231,''Active follow-up is not assigned to this counselor.'',1;
  IF NOT EXISTS (SELECT 1 FROM dbo.FollowUpRescheduleRequest WITH(UPDLOCK,HOLDLOCK)
    WHERE RequestID=@RequestID AND FollowUpID=@FollowUpID AND RequestStatus=''Pending'' AND RequestedBy=''Student''
      AND RequestedStartAt=@Start AND RequestedEndAt=@Finish)
    THROW 52232,''Reschedule request is no longer pending.'',1;
  /* Hide only this follow-up from validator''s existing overlap check. */
  IF EXISTS (SELECT @LockFollowUp,@LockStart,@LockEnd,@OldLockDate EXCEPT SELECT @FollowUpID,@Start,@Finish,@OldDate)
        THROW 53432,''Schedule changed while acquiring the day lock.'',1;
   UPDATE dbo.SessionFollowUp SET FollowUpStatus=''Cancelled'' WHERE FollowUpID=@FollowUpID;
  SET @BookingDate=CONVERT(DATE,@Start);
  SET @BookingStart=CONVERT(TIME(0),@Start);
  SET @BookingEnd=CONVERT(TIME(0),@Finish);
  EXEC dbo.spCL_ValidateBooking @AppointmentID=NULL,@EmployeeID=@EmployeeID,
     @AppointmentDate=@BookingDate,@StartTime=@BookingStart,@EndTime=@BookingEnd;
  UPDATE dbo.SessionFollowUp
     SET FollowUpStatus=''Pending'',ScheduledStartAt=@Start,ScheduledEndAt=@Finish,TargetDate=CONVERT(DATE,@Start)
   WHERE FollowUpID=@FollowUpID;
  UPDATE dbo.FollowUpRescheduleRequest SET RequestStatus=''Approved'',DecisionNote=@DecisionNote,DecidedAt=SYSDATETIME()
   WHERE RequestID=@RequestID;
  INSERT dbo.Notification(IDNumber,Content,[Timestamp],NotificationStatus)
    VALUES(@Student,CONCAT(''Your follow-up reschedule request was approved. New schedule: '',CONVERT(VARCHAR(19),@Start,120),''.''),GETDATE(),0);
  COMMIT TRANSACTION;
 END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK TRANSACTION;THROW;END CATCH;
END;
');
IF HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_ApproveReschedule')),CHAR(13),''))<>0x34c11d6ea200f754922a86905f29ac2473bafcb0ea098eacaecc181c9926a309
    THROW 56438,'Revised definition differs for spCL_FollowUp_ApproveReschedule.',1;

IF HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_Cancel')))<>0x8b587c1a8f2dcbdc6e291b0d0b92d6c7dcedcc0791875d31cdfe1e5434d91656
    THROW 56438,'Accepted definition differs for spCL_FollowUp_Cancel.',1;
EXEC(N'ALTER PROCEDURE dbo.spCL_FollowUp_Cancel
 @FollowUpID INT,@EmployeeID VARCHAR(7),@Reason VARCHAR(MAX)=NULL
AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 BEGIN TRY
  BEGIN TRANSACTION;
  DECLARE @Student VARCHAR(7);
  SELECT @Student=cs.IDNumber
  FROM dbo.SessionFollowUp f WITH(UPDLOCK,HOLDLOCK)
  JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID
  JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
  WHERE f.FollowUpID=@FollowUpID AND f.FollowUpStatus=''Pending'' AND COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID)=@EmployeeID;
  IF @Student IS NULL THROW 52270,''Active follow-up for this counselor not found.'',1;
  UPDATE dbo.SessionFollowUp SET FollowUpStatus=''Cancelled'' WHERE FollowUpID=@FollowUpID;
  UPDATE dbo.FollowUpRescheduleRequest SET RequestStatus=''Superseded'',DecisionNote=''Follow-up cancelled.'',DecidedAt=SYSDATETIME()
   WHERE FollowUpID=@FollowUpID AND RequestStatus=''Pending'';
  INSERT dbo.Notification(IDNumber,Content,[Timestamp],NotificationStatus)
    VALUES(@Student,''Your follow-up counseling session has been cancelled.'',GETDATE(),0);
  COMMIT TRANSACTION;
 END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK TRANSACTION;THROW;END CATCH;
END;
');
IF HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_Cancel')),CHAR(13),''))<>0x07940c13800f983af690219ef0abc3f19e3a39cb360c0da9a1940dc79855217d
    THROW 56438,'Revised definition differs for spCL_FollowUp_Cancel.',1;

IF HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_Complete')))<>0x083b02ac169959bd3aad9375f7e75b19458c3920a42c93da96c881b4ecf2a3f0
    THROW 56438,'Accepted definition differs for spCL_FollowUp_Complete.',1;
EXEC(N'ALTER PROCEDURE dbo.spCL_FollowUp_Complete
 @FollowUpID INT,@EmployeeID VARCHAR(7),@ActualStartAt DATETIME2(0),
 @ActualEndAt DATETIME2(0),@CounselingReport VARCHAR(MAX)
AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 IF @ActualStartAt IS NULL OR @ActualEndAt<=@ActualStartAt
  THROW 52260,''Actual counseling start/end times are invalid.'',1;
 IF NULLIF(LTRIM(RTRIM(@CounselingReport)),'''') IS NULL THROW 52261,''Counseling report is required.'',1;
 BEGIN TRY
  BEGIN TRANSACTION;
  DECLARE @Student VARCHAR(7);
  SELECT @Student=cs.IDNumber
  FROM dbo.SessionFollowUp f WITH(UPDLOCK,HOLDLOCK)
  JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID
  JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
  WHERE f.FollowUpID=@FollowUpID AND f.FollowUpStatus=''Pending'' AND COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID)=@EmployeeID;
  IF @Student IS NULL THROW 52262,''Active follow-up for this counselor not found.'',1;
  UPDATE dbo.SessionFollowUp SET FollowUpStatus=''Completed'',ActualStartAt=@ActualStartAt,
     ActualEndAt=@ActualEndAt,CounselingReport=@CounselingReport,CompletedAt=SYSDATETIME()
  WHERE FollowUpID=@FollowUpID;
  UPDATE dbo.FollowUpRescheduleRequest SET RequestStatus=''Superseded'',
     DecisionNote=''Follow-up was completed.'',DecidedAt=SYSDATETIME()
   WHERE FollowUpID=@FollowUpID AND RequestStatus=''Pending'';
  INSERT dbo.Notification(IDNumber,Content,[Timestamp],NotificationStatus)
    VALUES(@Student,''Your follow-up counseling session has been completed and moved to appointment history.'',GETDATE(),0);
  COMMIT TRANSACTION;
 END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK TRANSACTION;THROW;END CATCH;
END;
');
IF HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_Complete')),CHAR(13),''))<>0x9d888ec89554a65c38c8e9457650ce8e1338e46580022cfd4e32a0d8b52d690a
    THROW 56438,'Revised definition differs for spCL_FollowUp_Complete.',1;

IF HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_CounselorReschedule')))<>0x99ddb191b99d382bf2cc3a508ecdc173fa75338a547569209abc20d534b1a1b4
    THROW 56438,'Accepted definition differs for spCL_FollowUp_CounselorReschedule.',1;
EXEC(N'ALTER PROCEDURE dbo.spCL_FollowUp_CounselorReschedule
 @FollowUpID INT,@EmployeeID VARCHAR(7),@NewStartAt DATETIME2(0),@NewEndAt DATETIME2(0)
AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 IF @NewStartAt IS NULL OR @NewEndAt<=@NewStartAt OR CONVERT(DATE,@NewStartAt)<>CONVERT(DATE,@NewEndAt)
   THROW 52250,''New schedule must have valid start and end on same date.'',1;
 BEGIN TRY
  BEGIN TRANSACTION;
   DECLARE @LockDate date=CONVERT(date,@NewStartAt), @OldLockDate date;
   SELECT @OldLockDate=CONVERT(date,f.ScheduledStartAt)
   FROM dbo.SessionFollowUp f WITH (READCOMMITTEDLOCK)
   JOIN dbo.StudentAssessment sa WITH (READCOMMITTEDLOCK) ON sa.AssessmentID=f.AssessmentID
   JOIN dbo.CounselingSession cs WITH (READCOMMITTEDLOCK) ON cs.SessionID=sa.SessionID
   WHERE f.FollowUpID=@FollowUpID AND f.FollowUpStatus=''Pending'' AND COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID)=@EmployeeID;
   IF @EmployeeID IS NOT NULL AND @LockDate IS NOT NULL
       EXEC dbo.spCL_LockCounselorDays @EmployeeID, @LockDate, @OldLockDate;
  DECLARE @Student VARCHAR(7),@OldStart DATETIME2(0),@OldEnd DATETIME2(0),
          @BookingDate DATE,@BookingStart TIME(0),@BookingEnd TIME(0);
  SELECT @Student=cs.IDNumber,@OldStart=f.ScheduledStartAt,@OldEnd=f.ScheduledEndAt
  FROM dbo.SessionFollowUp f WITH(UPDLOCK,HOLDLOCK)
  JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID
  JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
  WHERE f.FollowUpID=@FollowUpID AND f.FollowUpStatus=''Pending'' AND COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID)=@EmployeeID;
  IF @Student IS NULL THROW 52251,''Active follow-up for this counselor not found.'',1;
  IF @OldStart=@NewStartAt AND @OldEnd=@NewEndAt THROW 52252,''Schedule has not changed.'',1;
  IF EXISTS (SELECT @OldLockDate EXCEPT SELECT CONVERT(date,@OldStart))
        THROW 53432,''Schedule changed while acquiring the day lock.'',1;
   UPDATE dbo.SessionFollowUp SET FollowUpStatus=''Cancelled'' WHERE FollowUpID=@FollowUpID;
  SET @BookingDate=CONVERT(DATE,@NewStartAt);
  SET @BookingStart=CONVERT(TIME(0),@NewStartAt);
  SET @BookingEnd=CONVERT(TIME(0),@NewEndAt);
  EXEC dbo.spCL_ValidateBooking @AppointmentID=NULL,@EmployeeID=@EmployeeID,
     @AppointmentDate=@BookingDate,@StartTime=@BookingStart,@EndTime=@BookingEnd;
  UPDATE dbo.SessionFollowUp SET FollowUpStatus=''Pending'',ScheduledStartAt=@NewStartAt,
   ScheduledEndAt=@NewEndAt,TargetDate=CONVERT(DATE,@NewStartAt) WHERE FollowUpID=@FollowUpID;
  UPDATE dbo.FollowUpRescheduleRequest
     SET RequestStatus=''Superseded'',DecisionNote=''Follow-up schedule changed by counselor.'',DecidedAt=SYSDATETIME()
   WHERE FollowUpID=@FollowUpID AND RequestStatus=''Pending'';
  INSERT dbo.Notification(IDNumber,Content,[Timestamp],NotificationStatus)
    VALUES(@Student,CONCAT(''Your counselor rescheduled your follow-up to '',CONVERT(VARCHAR(19),@NewStartAt,120),''.''),GETDATE(),0);
  COMMIT TRANSACTION;
 END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK TRANSACTION;THROW;END CATCH;
END;
');
IF HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_CounselorReschedule')),CHAR(13),''))<>0xcd3ef945520e9bcc6d3e36d6877e127c04067dee9d458551c2a5f472e6b9bf6b
    THROW 56438,'Revised definition differs for spCL_FollowUp_CounselorReschedule.',1;

IF HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_DeclineReschedule')))<>0x1c3f40594d4da693eda0e0afaf27e8452b406cde46ddb60af3a8b759b745ae08
    THROW 56438,'Accepted definition differs for spCL_FollowUp_DeclineReschedule.',1;
EXEC(N'ALTER PROCEDURE dbo.spCL_FollowUp_DeclineReschedule
 @RequestID INT,@EmployeeID VARCHAR(7),@DecisionNote VARCHAR(MAX)=NULL
AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 BEGIN TRY
  BEGIN TRANSACTION;
  DECLARE @Student VARCHAR(7);
  SELECT @Student=cs.IDNumber
  FROM dbo.FollowUpRescheduleRequest r WITH(UPDLOCK,HOLDLOCK)
  JOIN dbo.SessionFollowUp f ON f.FollowUpID=r.FollowUpID
  JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID
  JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
  WHERE r.RequestID=@RequestID AND r.RequestStatus=''Pending'' AND r.RequestedBy=''Student''
    AND f.FollowUpStatus=''Pending'' AND COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID)=@EmployeeID;
  IF @Student IS NULL THROW 52240,''Pending request for this counselor not found.'',1;
  UPDATE dbo.FollowUpRescheduleRequest
     SET RequestStatus=''Declined'',DecisionNote=@DecisionNote,DecidedAt=SYSDATETIME()
   WHERE RequestID=@RequestID AND RequestStatus=''Pending'';
  INSERT dbo.Notification(IDNumber,Content,[Timestamp],NotificationStatus)
    VALUES(@Student,''Your follow-up reschedule request was declined. The existing schedule remains in place.'',GETDATE(),0);
  COMMIT TRANSACTION;
 END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK TRANSACTION;THROW;END CATCH;
END;
');
IF HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_DeclineReschedule')),CHAR(13),''))<>0x7381eedc98a6a68aa1f0d2a34805a5793292c65cbbfc22a5c77eb855cada6fe2
    THROW 56438,'Revised definition differs for spCL_FollowUp_DeclineReschedule.',1;

IF HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_LockScheduleKeys')))<>0x99c6dea350d5d65cfcfb79e1a9aac993bf091866dc48bd1764f416ee84a396ff
    THROW 56438,'Accepted definition differs for spCL_LockScheduleKeys.',1;
EXEC(N'ALTER PROCEDURE dbo.spCL_LockScheduleKeys
    @AppointmentID int,
    @TargetDate date = NULL,
    @IncludeDependents bit = 0
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 THROW 53431,''The schedule lock requires a caller transaction.'',1;

    DECLARE @Keys dbo.CL_CounselorDayKey, @Observed dbo.CL_CounselorDayKey;
    DECLARE @Original nvarchar(max), @ObservedOriginal nvarchar(max);
    DECLARE @Negotiation nvarchar(max), @ObservedNegotiation nvarchar(max);

    SELECT @Original=(SELECT IDNumber,EmployeeID,AppointmentDate,AppointmentTime,StartTime,EndTime
                      FROM dbo.Appointment WITH (READCOMMITTEDLOCK)
                      WHERE AppointmentID=@AppointmentID FOR JSON PATH,INCLUDE_NULL_VALUES);
    SELECT @Negotiation=(SELECT RescheduleHistoryID,ProposedStartDateTime,ProposedEndDateTime,ProposalCounselorID
                         FROM dbo.AppointmentRescheduleHistory WITH (READCOMMITTEDLOCK,INDEX(UX_ARH_OnePendingPerAppointment),FORCESEEK)
                         WHERE AppointmentID=@AppointmentID AND ProposalStatus=''Pending''
                         FOR JSON PATH,INCLUDE_NULL_VALUES);

    INSERT @Keys
    SELECT a.EmployeeID,k.ScheduleDay
    FROM dbo.Appointment a WITH (READCOMMITTEDLOCK)
    CROSS APPLY (VALUES(a.AppointmentDate),(@TargetDate)) k(ScheduleDay)
    WHERE a.AppointmentID=@AppointmentID AND a.EmployeeID IS NOT NULL AND k.ScheduleDay IS NOT NULL
    UNION ALL
    SELECT h.ProposalCounselorID,CONVERT(date,h.ProposedStartDateTime)
    FROM dbo.AppointmentRescheduleHistory h WITH (READCOMMITTEDLOCK,INDEX(UX_ARH_OnePendingPerAppointment),FORCESEEK)
    WHERE h.AppointmentID=@AppointmentID AND h.ProposalStatus=''Pending'' AND h.ProposalCounselorID IS NOT NULL
    UNION ALL
    SELECT a.EmployeeID,CONVERT(date,s.StartScheduleDate)
    FROM dbo.Appointment a WITH (READCOMMITTEDLOCK)
    JOIN dbo.AppointmentSchedule s WITH (READCOMMITTEDLOCK) ON s.AppointmentID=a.AppointmentID
    WHERE a.AppointmentID=@AppointmentID AND a.EmployeeID IS NOT NULL
      AND s.IsAcceptedByStudent=0
    UNION ALL
    SELECT COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID),CONVERT(date,f.ScheduledStartAt)
    FROM dbo.CounselingSession cs WITH (READCOMMITTEDLOCK)
    JOIN dbo.StudentAssessment sa WITH (READCOMMITTEDLOCK) ON sa.SessionID=cs.SessionID
    JOIN dbo.SessionFollowUp f WITH (READCOMMITTEDLOCK) ON f.AssessmentID=sa.AssessmentID
    WHERE @IncludeDependents=1 AND cs.AppointmentID=@AppointmentID AND cs.EmployeeID IS NOT NULL
      AND f.FollowUpStatus=''Pending'' AND f.ScheduledStartAt IS NOT NULL AND f.ScheduledEndAt IS NOT NULL;

    DECLARE @Canonical TABLE(EmployeeID varchar(7) COLLATE Latin1_General_100_BIN2,ScheduleDay date);
    INSERT @Canonical
    SELECT DISTINCT RTRIM(c.EmployeeID) COLLATE Latin1_General_100_BIN2,k.ScheduleDay
    FROM @Keys k JOIN dbo.Counselor c WITH (READCOMMITTEDLOCK) ON c.EmployeeID=k.EmployeeID;
    DECLARE @Employee varchar(7), @Day date;
    DECLARE days CURSOR LOCAL FAST_FORWARD FOR SELECT EmployeeID,ScheduleDay FROM @Canonical ORDER BY EmployeeID,ScheduleDay;
    OPEN days;
    FETCH NEXT FROM days INTO @Employee,@Day;
    WHILE @@FETCH_STATUS=0
    BEGIN
        EXEC dbo.spCL_LockCounselorDays @Employee,@Day;
        FETCH NEXT FROM days INTO @Employee,@Day;
    END;
    CLOSE days;
    DEALLOCATE days;

    DECLARE @Resource nvarchar(255)=CONCAT(''CLRescheduleV2:'',@AppointmentID), @LockResult int;
    EXEC @LockResult=sys.sp_getapplock @Resource=@Resource,@LockMode=''Exclusive'',
        @LockOwner=''Transaction'',@DbPrincipal=''public'',@LockTimeout=10000;
    IF @LockResult<0 THROW 53121,''Could not lock the appointment proposal.'',1;

    SELECT @ObservedOriginal=(SELECT IDNumber,EmployeeID,AppointmentDate,AppointmentTime,StartTime,EndTime
                              FROM dbo.Appointment WITH (UPDLOCK,HOLDLOCK)
                              WHERE AppointmentID=@AppointmentID FOR JSON PATH,INCLUDE_NULL_VALUES);
    SELECT @ObservedNegotiation=(SELECT RescheduleHistoryID,ProposedStartDateTime,ProposedEndDateTime,ProposalCounselorID
                                 FROM dbo.AppointmentRescheduleHistory WITH (UPDLOCK,INDEX(UX_ARH_OnePendingPerAppointment),FORCESEEK)
                                 WHERE AppointmentID=@AppointmentID AND ProposalStatus=''Pending''
                                 FOR JSON PATH,INCLUDE_NULL_VALUES);
    IF EXISTS (SELECT @Original,@Negotiation EXCEPT SELECT @ObservedOriginal,@ObservedNegotiation)
        THROW 53432,''Schedule changed while acquiring its locks.'',1;

    INSERT @Observed
    SELECT a.EmployeeID,k.ScheduleDay
    FROM dbo.Appointment a
    CROSS APPLY (VALUES(a.AppointmentDate),(@TargetDate)) k(ScheduleDay)
    WHERE a.AppointmentID=@AppointmentID AND a.EmployeeID IS NOT NULL AND k.ScheduleDay IS NOT NULL
    UNION ALL
    SELECT h.ProposalCounselorID,CONVERT(date,h.ProposedStartDateTime)
    FROM dbo.AppointmentRescheduleHistory h WITH (INDEX(UX_ARH_OnePendingPerAppointment),FORCESEEK)
    WHERE h.AppointmentID=@AppointmentID AND h.ProposalStatus=''Pending'' AND h.ProposalCounselorID IS NOT NULL
    UNION ALL
    SELECT a.EmployeeID,CONVERT(date,s.StartScheduleDate)
    FROM dbo.Appointment a JOIN dbo.AppointmentSchedule s WITH (UPDLOCK,HOLDLOCK) ON s.AppointmentID=a.AppointmentID
    WHERE a.AppointmentID=@AppointmentID AND a.EmployeeID IS NOT NULL
      AND s.IsAcceptedByStudent=0
    UNION ALL
    SELECT COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID),CONVERT(date,f.ScheduledStartAt)
    FROM dbo.CounselingSession cs WITH (UPDLOCK,HOLDLOCK)
    JOIN dbo.StudentAssessment sa WITH (UPDLOCK,HOLDLOCK) ON sa.SessionID=cs.SessionID
    JOIN dbo.SessionFollowUp f WITH (UPDLOCK,HOLDLOCK) ON f.AssessmentID=sa.AssessmentID
    WHERE @IncludeDependents=1 AND cs.AppointmentID=@AppointmentID AND cs.EmployeeID IS NOT NULL
      AND f.FollowUpStatus=''Pending'' AND f.ScheduledStartAt IS NOT NULL AND f.ScheduledEndAt IS NOT NULL;
    IF EXISTS (SELECT * FROM @Observed EXCEPT SELECT * FROM @Keys)
       OR EXISTS (SELECT * FROM @Keys EXCEPT SELECT * FROM @Observed)
        THROW 53432,''Schedule dependencies changed while acquiring their locks.'',1;
END;
');
IF HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_LockScheduleKeys')),CHAR(13),''))<>0x8e71e337f25dc3c984fe692477484bd6b75df8bcb66eb589d30460a3a03e6a23
    THROW 56438,'Revised definition differs for spCL_LockScheduleKeys.',1;

IF HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_ValidateBooking')))<>0x03d907c1eb77f04ddfa803eb2d00b308e5dc92bd24f07f9ca1d01a06206a8235
    THROW 56438,'Accepted definition differs for spCL_ValidateBooking.',1;
EXEC(N'/* CounselLink: counselor-initiated normal appointment reschedule patch.
   Prepared from Results.csv (Nov 19, 2026).
   REVIEW & BACK UP existing definitions before executing.
   Does not alter any follow-up SPs or schema.
   Confirmed (2) remains booked while a proposal is pending.
   Legacy Requested (1) -> Rescheduled (4) behavior is preserved.
   Decline procedure handles Confirmed (2) pending proposals only.
   IMPORTANT: App code must expose the decline operation separately.
*/

-- spCL_ValidateBooking
/* Derived from user''s live Results.csv export. Changes only two stored procedures.    BACK UP live procedure definitions first. No tables or records are changed.    Execute in the live SmarterASP database after reviewing changes.    The appointment Insert and Confirm SPs are deliberately NOT overwritten. */ /* Explicitly lock counselor+date, even across separate appointment/blocked-slot tables.    Must be called from within a caller''s transaction. */ ALTER PROCEDURE dbo.spCL_ValidateBooking     @AppointmentID INT=NULL,     @EmployeeID VARCHAR(7),     @AppointmentDate DATE,     @StartTime TIME(0),     @EndTime TIME(0), @IgnoreV2ProposalID int=NULL AS BEGIN     SET NOCOUNT ON;     IF @EmployeeID IS NULL OR @AppointmentDate IS NULL OR @StartTime IS NULL OR @EndTime IS NULL         THROW 51910, ''Counselor, date, startTime and endTime are required.'',1;     IF @EndTime <= @StartTime THROW 51911, ''endTime must be after startTime.'',1;     IF DATEADD(SECOND,DATEDIFF(SECOND,CONVERT(TIME,''00:00''),@StartTime),CONVERT(DATETIME2(0),@AppointmentDate))           <= DATEADD(HOUR,8,SYSUTCDATETIME())         THROW 51912,''Cannot book a past time.'',1;     DECLARE @WeekdayIndex INT=((DATEDIFF(DAY,''19000101'',@AppointmentDate)%7+7)%7);     IF @WeekdayIndex IN(5,6) OR @StartTime<CONVERT(TIME,''07:30'')        OR @EndTime>CASE WHEN @WeekdayIndex=4 THEN CONVERT(TIME,''16:30'') ELSE CONVERT(TIME,''17:30'') END        OR (@StartTime<CONVERT(TIME,''13:00'') AND @EndTime>CONVERT(TIME,''12:30''))        OR DATEDIFF(MINUTE,@StartTime,@EndTime)>120         THROW 51909,''Booking must fit office hours and cannot cross lunch.'',1;     EXEC dbo.spCL_LockCounselorDays @EmployeeID, @AppointmentDate;     IF NOT EXISTS (SELECT 1 FROM dbo.CounselorSchedule           WHERE EmployeeID=@EmployeeID AND ScheduleDay=@AppointmentDate AND IsAvailable=1           AND StartTime<=@StartTime AND EndTime>=@EndTime)         THROW 51915,''Counselor is not scheduled for this entire slot.'',1;     IF EXISTS (SELECT 1 FROM dbo.CounselorSchedule           WHERE EmployeeID=@EmployeeID AND ScheduleDay=@AppointmentDate AND IsAvailable=0           AND StartTime<@EndTime AND EndTime>@StartTime)         THROW 51916,''Counselor is unavailable for this slot.'',1;     IF EXISTS (SELECT 1 FROM dbo.CounselorBlockedSlot           WHERE EmployeeID=@EmployeeID AND SlotDate=@AppointmentDate           AND StartTime<@EndTime AND EndTime>@StartTime)         THROW 51917,''Slot has been blocked by the counselor.'',1;     IF EXISTS (SELECT 1 FROM dbo.Appointment a WITH (UPDLOCK,HOLDLOCK)           WHERE a.EmployeeID=@EmployeeID AND a.AppointmentDate=@AppointmentDate           AND a.AppointmentStatusID = 2 AND a.AttendanceStatusID <> 3           AND (@AppointmentID IS NULL OR a.AppointmentID<>@AppointmentID)           AND COALESCE(a.StartTime,a.AppointmentTime)<@EndTime           AND COALESCE(a.EndTime,CONVERT(TIME(0),DATEADD(MINUTE,               CASE WHEN a.AppointmentTime >= CONVERT(TIME(0),''17:00'') THEN 30 ELSE 60 END,               CONVERT(DATETIME2(0),a.AppointmentTime))))>@StartTime)         THROW 51918,''The counselor already has an appointment overlapping this slot.'',1;     IF EXISTS (SELECT 1 FROM dbo.AppointmentSchedule aps           JOIN dbo.Appointment a ON a.AppointmentID=aps.AppointmentID           WHERE a.EmployeeID=@EmployeeID AND a.AppointmentStatusID IN (2,4) AND aps.IsAcceptedByStudent=0           AND (@AppointmentID IS NULL OR a.AppointmentID<>@AppointmentID)           AND aps.StartScheduleDate < DATEADD(SECOND,DATEDIFF(SECOND,CONVERT(TIME,''00:00''),@EndTime),CONVERT(DATETIME2(0),@AppointmentDate))           AND aps.EndScheduleDate > DATEADD(SECOND,DATEDIFF(SECOND,CONVERT(TIME,''00:00''),@StartTime),CONVERT(DATETIME2(0),@AppointmentDate)))         THROW 51919,''There is a pending reschedule overlapping this slot.'',1;      /* Follow-up bookings are separate records sharing the root AppointmentID.        A scheduled pending follow-up occupies the counselor''s calendar. */     IF EXISTS (         SELECT 1         FROM dbo.SessionFollowUp AS f WITH (UPDLOCK,HOLDLOCK)         JOIN dbo.StudentAssessment AS sa ON sa.AssessmentID=f.AssessmentID         JOIN dbo.CounselingSession AS cs ON cs.SessionID=sa.SessionID         WHERE COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID)=@EmployeeID           AND f.FollowUpStatus=''Pending''           AND f.ScheduledStartAt IS NOT NULL           AND f.ScheduledEndAt IS NOT NULL           AND f.ScheduledStartAt < DATEADD(SECOND,DATEDIFF(SECOND,CONVERT(TIME(0),''00:00''),@EndTime),CONVERT(DATETIME2(0),@AppointmentDate))           AND f.ScheduledEndAt > DATEADD(SECOND,DATEDIFF(SECOND,CONVERT(TIME(0),''00:00''),@StartTime),CONVERT(DATETIME2(0),@AppointmentDate))     ) THROW 52021,''The counselor already has a scheduled follow-up overlapping this slot.'',1;  
    DECLARE @NowPh datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME());
    IF EXISTS (SELECT 1 FROM dbo.fnCL_ActiveV2Reservations(@NowPh) v
        WHERE v.EmployeeID=@EmployeeID
          AND v.ProposedStartDateTime<DATEADD(second,DATEDIFF(second,CONVERT(time(0),''00:00''),@EndTime),CONVERT(datetime2(0),@AppointmentDate))
          AND v.ProposedEndDateTime>DATEADD(second,DATEDIFF(second,CONVERT(time(0),''00:00''),@StartTime),CONVERT(datetime2(0),@AppointmentDate))
          AND CASE WHEN v.AppointmentID=@AppointmentID AND v.RescheduleHistoryID=@IgnoreV2ProposalID THEN 0 ELSE 1 END=1)
        THROW 51919,''There is a pending reschedule overlapping this slot.'',1;
END;
');
IF HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_ValidateBooking')),CHAR(13),''))<>0xb49a196c8b08aad6b3631b0b14f67a3f18aa44b325107d487f2bcdaf01f7f044
    THROW 56438,'Revised definition differs for spCL_ValidateBooking.',1;

IF HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('dbo.spCounselorAvailability_Select')))<>0x7ab6cd41aebf59886be3e27f7bc3bec4b82d67d8a64bfc3e91bcf5d4e3057b32
    THROW 56438,'Accepted definition differs for spCounselorAvailability_Select.',1;
EXEC(N'
-- spCounselorAvailability_Select
 /* Schedule: only Confirmed (2) is Booked. Draft (5) and Requested (1) do not occupy.    Other block rules including unaccepted reschedules, disabled schedules, past dates, and manual blocks are preserved. */ /* Replaces binary Available/Unavailable with UI''s Available/Booked/Blocked,    without exposing any student information. Friday has a 16:00-16:30 last slot. */ ALTER PROCEDURE dbo.spCounselorAvailability_Select     @EmployeeID VARCHAR(7),@StartDate DATE,@EndDate DATE AS BEGIN     SET NOCOUNT ON;     IF NULLIF(LTRIM(RTRIM(@EmployeeID)),'''') IS NULL THROW 51960,''employeeId is required.'',1;     IF @StartDate IS NULL OR @EndDate IS NULL OR @EndDate<@StartDate OR DATEDIFF(DAY,@StartDate,@EndDate)>41         THROW 51961,''Date range must be 1 to 42 days.'',1;     IF NOT EXISTS(SELECT 1 FROM dbo.Counselor WHERE EmployeeID=@EmployeeID)         THROW 51962,''Unknown counselor.'',1;     DECLARE @NowPh datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME()); ;WITH D AS (         SELECT @StartDate AS SlotDate         UNION ALL SELECT DATEADD(DAY,1,SlotDate) FROM D WHERE SlotDate<@EndDate     ), S AS (         SELECT v.StartMin,v.EndMin FROM (VALUES             (450,510),(510,570),(570,630),(630,690),(690,750),             (780,840),(840,900),(900,960),(960,1020),(1020,1050),(960,990)         ) v(StartMin,EndMin)     ), Slots AS (         SELECT d.SlotDate,s.StartMin,s.EndMin,             CONVERT(TIME(0),DATEADD(MINUTE,s.StartMin,CONVERT(DATETIME2(0),''19000101''))) AS StartTime,             CONVERT(TIME(0),DATEADD(MINUTE,s.EndMin,CONVERT(DATETIME2(0),''19000101''))) AS EndTime,             ((DATEDIFF(DAY,''19000101'',d.SlotDate)%7+7)%7) AS WeekdayIndex         FROM D d CROSS JOIN S s         WHERE (((DATEDIFF(DAY,''19000101'',d.SlotDate)%7+7)%7)=4 AND NOT (s.StartMin=960 AND s.EndMin=1020)                    AND s.StartMin<1020 AND s.EndMin<=990)            OR (((DATEDIFF(DAY,''19000101'',d.SlotDate)%7+7)%7)<>4 AND NOT (s.StartMin=960 AND s.EndMin=990))     )     SELECT s.SlotDate AS ScheduleDate,s.StartTime,s.EndTime,         CAST(CASE WHEN booked.IsBooked=1 OR blocked.IsBlocked=1 THEN 0 ELSE 1 END AS BIT) AS IsAvailable,         CASE WHEN booked.IsBooked=1 THEN ''Booked''              WHEN blocked.IsBlocked=1 THEN ''Blocked''              ELSE ''Available'' END AS Status     FROM Slots s     CROSS APPLY (SELECT CAST(CASE WHEN EXISTS (         SELECT 1 FROM dbo.Appointment a         WHERE a.EmployeeID=@EmployeeID AND a.AppointmentDate=s.SlotDate           AND a.AppointmentStatusID=2 AND a.AttendanceStatusID<>3           AND COALESCE(a.StartTime,a.AppointmentTime)<s.EndTime           AND COALESCE(a.EndTime,CONVERT(TIME(0),DATEADD(MINUTE,                CASE WHEN a.AppointmentTime>=CONVERT(TIME,''17:00'') THEN 30 ELSE 60 END,                CONVERT(DATETIME2(0),a.AppointmentTime))))>s.StartTime      ) OR EXISTS (          SELECT 1          FROM dbo.SessionFollowUp f          JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID          JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID          WHERE COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID)=@EmployeeID            AND f.FollowUpStatus=''Pending''            AND f.ScheduledStartAt IS NOT NULL AND f.ScheduledEndAt IS NOT NULL            AND f.ScheduledStartAt < DATEADD(MINUTE,s.EndMin,CONVERT(DATETIME2(0),s.SlotDate))            AND f.ScheduledEndAt > DATEADD(MINUTE,s.StartMin,CONVERT(DATETIME2(0),s.SlotDate))      ) THEN 1 ELSE 0 END AS BIT) AS IsBooked) booked     CROSS APPLY (SELECT CAST(CASE         WHEN EXISTS(SELECT 1 FROM dbo.AppointmentSchedule aps             JOIN dbo.Appointment a ON a.AppointmentID=aps.AppointmentID             WHERE a.EmployeeID=@EmployeeID AND a.AppointmentStatusID IN (2,4) AND aps.IsAcceptedByStudent=0               AND aps.StartScheduleDate<DATEADD(MINUTE,s.EndMin,CONVERT(DATETIME2(0),s.SlotDate))               AND aps.EndScheduleDate>DATEADD(MINUTE,s.StartMin,CONVERT(DATETIME2(0),s.SlotDate))         ) THEN 1         WHEN EXISTS (SELECT 1 FROM dbo.fnCL_ActiveV2Reservations(@NowPh) v
           WHERE v.EmployeeID=@EmployeeID
             AND v.ProposedStartDateTime<DATEADD(minute,s.EndMin,CONVERT(datetime2(0),s.SlotDate))
             AND v.ProposedEndDateTime>DATEADD(minute,s.StartMin,CONVERT(datetime2(0),s.SlotDate))) THEN 1
       WHEN s.WeekdayIndex IN(5,6) THEN 1         WHEN DATEADD(MINUTE,s.StartMin,CONVERT(DATETIME2(0),s.SlotDate))<=@NowPh THEN 1         WHEN NOT EXISTS(SELECT 1 FROM dbo.CounselorSchedule cs             WHERE cs.EmployeeID=@EmployeeID AND cs.ScheduleDay=s.SlotDate AND cs.IsAvailable=1               AND cs.StartTime<=s.StartTime AND cs.EndTime>=s.EndTime) THEN 1         WHEN EXISTS(SELECT 1 FROM dbo.CounselorSchedule cs             WHERE cs.EmployeeID=@EmployeeID AND cs.ScheduleDay=s.SlotDate AND cs.IsAvailable=0               AND cs.StartTime<s.EndTime AND cs.EndTime>s.StartTime) THEN 1         WHEN EXISTS(SELECT 1 FROM dbo.CounselorBlockedSlot b             WHERE b.EmployeeID=@EmployeeID AND b.SlotDate=s.SlotDate               AND b.StartTime<s.EndTime AND b.EndTime>s.StartTime) THEN 1         ELSE 0 END AS BIT) AS IsBlocked) blocked     ORDER BY s.SlotDate,s.StartMin     OPTION (MAXRECURSION 0); END; 
');
IF HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCounselorAvailability_Select')),CHAR(13),''))<>0x1d22d6e69a166e76794ca83741ae4f36d048ae2709cf339e420f15d34c2d5144
    THROW 56438,'Revised definition differs for spCounselorAvailability_Select.',1;

IF HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_Select')))<>0xbe0aeb83a9feedb699b8a258fc9d3f4c6470e66bd80c806147cf423c94ba988d
    THROW 56438,'Accepted definition differs for spCL_FollowUp_Select.',1;
EXEC(N'/* Shared lookup read: student appointment/history cards and counselor card.
   Only appointment-like follow-ups created by Phase 3B are returned. */
ALTER PROCEDURE dbo.spCL_FollowUp_Select
 @OriginalAppointmentID INT=NULL, @FollowUpID INT=NULL,
 @IDNumber VARCHAR(7)=NULL, @EmployeeID VARCHAR(7)=NULL,
 @View VARCHAR(12)=''All''
AS
BEGIN
 SET NOCOUNT ON;
 IF @View NOT IN (''All'',''Active'',''History'') THROW 52203,''View must be All, Active or History.'',1;
 SELECT f.FollowUpID,f.OriginalAppointmentID,f.FollowUpNumber,
        cs.IDNumber,COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID) AS EmployeeID,f.AssessmentID,
        f.ScheduledStartAt,f.ScheduledEndAt,f.ActualStartAt,f.ActualEndAt,
        CASE WHEN f.FollowUpStatus=''Pending'' THEN ''Scheduled'' ELSE f.FollowUpStatus END AS Status,
        CAST(CASE WHEN f.FollowUpStatus=''Pending'' THEN 1 ELSE 0 END AS BIT) AS IsActive,
        f.CompletedAt,
        CASE WHEN @EmployeeID IS NOT NULL THEN f.CounselingReport ELSE CAST(NULL AS VARCHAR(MAX)) END AS CounselingReport,
        CASE WHEN @EmployeeID IS NOT NULL THEN f.ActionRequired ELSE CAST(NULL AS VARCHAR(MAX)) END AS ActionRequired
 FROM dbo.SessionFollowUp f
 JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID
 JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
 WHERE f.OriginalAppointmentID IS NOT NULL AND f.FollowUpNumber IS NOT NULL
   AND (@OriginalAppointmentID IS NULL OR f.OriginalAppointmentID=@OriginalAppointmentID)
   AND (@FollowUpID IS NULL OR f.FollowUpID=@FollowUpID)
   AND (@IDNumber IS NULL OR cs.IDNumber=@IDNumber)
   AND (@EmployeeID IS NULL OR COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID)=@EmployeeID)
   AND (@View=''All'' OR (@View=''Active'' AND f.FollowUpStatus=''Pending'')
          OR (@View=''History'' AND f.FollowUpStatus=''Completed''))
 ORDER BY f.ScheduledStartAt DESC,f.FollowUpID DESC;
END;
');
IF HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_Select')),CHAR(13),''))<>0x21da9f8d58d0bef60e6503d882a3a2558d6ba0e61e3cd61fe31aa071422bc7cd
    THROW 56438,'Revised definition differs for spCL_FollowUp_Select.',1;

IF HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_RescheduleRequests_Select')))<>0xb475cdc7386cd10494d50be0daf15e7194244d7b1f06e57e1a0f01f781646ec6
    THROW 56438,'Accepted definition differs for spCL_FollowUp_RescheduleRequests_Select.',1;
EXEC(N'ALTER PROCEDURE dbo.spCL_FollowUp_RescheduleRequests_Select
 @FollowUpID INT=NULL,@EmployeeID VARCHAR(7)=NULL,@IDNumber VARCHAR(7)=NULL,@Status VARCHAR(15)=NULL
AS
BEGIN
 SET NOCOUNT ON;
 SELECT r.RequestID,r.FollowUpID,r.RequestedBy,r.RequestedStartAt,r.RequestedEndAt,
        r.RequestStatus,r.RequestNote,r.DecisionNote,r.RequestedAt,r.DecidedAt,
        f.OriginalAppointmentID,f.FollowUpNumber,cs.IDNumber,COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID) AS EmployeeID
 FROM dbo.FollowUpRescheduleRequest r
 JOIN dbo.SessionFollowUp f ON f.FollowUpID=r.FollowUpID
 JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID
 JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
 WHERE (@FollowUpID IS NULL OR r.FollowUpID=@FollowUpID)
   AND (@EmployeeID IS NULL OR COALESCE((SELECT responsibility.CurrentOwner FROM clauth.ManagedFollowUpResponsibility responsibility WHERE responsibility.FollowUpId=f.FollowUpId),cs.EmployeeID)=@EmployeeID)
   AND (@IDNumber IS NULL OR cs.IDNumber=@IDNumber)
   AND (@Status IS NULL OR r.RequestStatus=@Status)
 ORDER BY r.RequestedAt DESC,r.RequestID DESC;
END;
');
IF HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_RescheduleRequests_Select')),CHAR(13),''))<>0xc712fdc05f32e25ac3651d9385c24724be425d32074982da351ef7dabb3786e2
    THROW 56438,'Revised definition differs for spCL_FollowUp_RescheduleRequests_Select.',1;

IF HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_Create')))<>0x6eeff75dd5e9d98196b4a06323e5e0c27eb6d33bab54bfc0811dd5986989bbfa
    THROW 56438,'Accepted definition differs for spCL_FollowUp_Create.',1;
EXEC(N'/* APPLY only after reviewing the current live definition above.
   This keeps all other Phase 3B creation checks and booking rules intact. */
ALTER PROCEDURE dbo.spCL_FollowUp_Create
 @AssessmentID INT, @OriginalAppointmentID INT, @EmployeeID VARCHAR(7),
 @ScheduledStartAt DATETIME2(0), @ScheduledEndAt DATETIME2(0),
 @ActionRequired VARCHAR(MAX), @NewFollowUpID INT OUTPUT
AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 IF @ScheduledStartAt IS NULL OR @ScheduledEndAt IS NULL OR @ScheduledEndAt<=@ScheduledStartAt
   THROW 52210,''A valid start and end time are required.'',1;
 IF CAST(@ScheduledStartAt AS DATE)<>CAST(@ScheduledEndAt AS DATE)
   THROW 52211,''Follow-up must start and end on the same date.'',1;
 IF NULLIF(LTRIM(RTRIM(@ActionRequired)),'''') IS NULL THROW 52212,''ActionRequired is required.'',1;
 BEGIN TRY
  BEGIN TRANSACTION;
   DECLARE @LockDate date=CONVERT(date,@ScheduledStartAt);
   IF @EmployeeID IS NOT NULL
       EXEC dbo.spCL_LockCounselorDays @EmployeeID, @LockDate;
  DECLARE @IDNumber VARCHAR(7),@LockResult INT,@N INT,
          @CaseLockName NVARCHAR(255),@BookingDate DATE,@BookingStart TIME(0),@BookingEnd TIME(0);
  SELECT @IDNumber=cs.IDNumber
  FROM dbo.StudentAssessment sa WITH (UPDLOCK,HOLDLOCK)
  JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
  JOIN dbo.Appointment a ON a.AppointmentID=cs.AppointmentID
  WHERE sa.AssessmentID=@AssessmentID AND cs.AppointmentID=@OriginalAppointmentID
    AND COALESCE((SELECT responsibility.CurrentOwner FROM clauth.CaseResponsibility responsibility WHERE responsibility.CaseId=@OriginalAppointmentID),cs.EmployeeID)=@EmployeeID AND (sa.IsFollowUpNeeded=1 OR sa.IsForMonitoring=1);
  IF @IDNumber IS NULL THROW 52213,''Flagged assessment, original appointment or counselor does not match.'',1;
  SET @CaseLockName=CONCAT(N''CLFollowUpCase:'',CONVERT(NVARCHAR(20),@OriginalAppointmentID));
  EXEC @LockResult=sys.sp_getapplock @Resource=@CaseLockName,
       @LockMode=''Exclusive'',@LockOwner=''Transaction'',@LockTimeout=10000;
  IF @LockResult<0 THROW 52214,''Could not lock follow-up case.'',1;
  /* One active follow-up per original case. Pending is the stored value
     exposed as Scheduled by spCL_FollowUp_Select. Case applock serializes
     concurrent calls to this procedure for the same original appointment. */
  IF EXISTS (
      SELECT 1
      FROM dbo.SessionFollowUp f WITH (UPDLOCK,HOLDLOCK)
      WHERE f.OriginalAppointmentID=@OriginalAppointmentID
        AND f.FollowUpStatus=''Pending''
        AND f.ScheduledStartAt IS NOT NULL
  )
    THROW 52216,''An active follow-up already exists for this appointment. Complete or cancel it before scheduling another.'',1;
  /* Old linked-appointment follow-ups count toward the same six-encounter maximum. */
  IF (SELECT COUNT_BIG(*) FROM dbo.SessionFollowUp f WITH(UPDLOCK,HOLDLOCK)
      JOIN dbo.StudentAssessment sa ON sa.AssessmentID=f.AssessmentID
      JOIN dbo.CounselingSession cs ON cs.SessionID=sa.SessionID
      WHERE cs.AppointmentID=@OriginalAppointmentID)
     + (SELECT COUNT_BIG(*) FROM dbo.Appointment WITH(UPDLOCK,HOLDLOCK)
         WHERE InitialAppointmentID=@OriginalAppointmentID) >=6
   THROW 52215,''Maximum of six follow-ups reached.'',1;
  IF EXISTS(SELECT 1 FROM clauth.CaseTransferEvent WITH(HOLDLOCK) WHERE CaseId=@OriginalAppointmentID)
    AND NOT EXISTS(SELECT 1 FROM clauth.CaseResponsibility r WITH(HOLDLOCK)
      JOIN clauth.ClinicalHandoff h WITH(HOLDLOCK) ON h.CaseId=r.CaseId AND h.RecipientAccount=r.CurrentAccount
      JOIN clauth.ClinicalHandoffItem i WITH(HOLDLOCK) ON i.HandoffId=h.HandoffId
      WHERE r.CaseId=@OriginalAppointmentID AND r.CurrentOwner=@EmployeeID AND i.ItemType=''assessment'' AND i.ItemId=@AssessmentID
        AND h.RevokedUtc IS NULL AND h.ActivatedUtc IS NOT NULL AND h.ExpiresUtc>SYSUTCDATETIME())
    THROW 52213,''Active assessment authorization is required.'',1;
  SELECT @N=MIN(v.N) FROM (VALUES (1),(2),(3),(4),(5),(6))v(N)
    WHERE NOT EXISTS(SELECT 1 FROM dbo.SessionFollowUp f WITH(UPDLOCK,HOLDLOCK)
         WHERE f.OriginalAppointmentID=@OriginalAppointmentID AND f.FollowUpNumber=v.N);
  IF @N IS NULL THROW 52215,''Maximum of six follow-ups reached.'',1;
  SET @BookingDate=CONVERT(DATE,@ScheduledStartAt);
  SET @BookingStart=CONVERT(TIME(0),@ScheduledStartAt);
  SET @BookingEnd=CONVERT(TIME(0),@ScheduledEndAt);
  EXEC dbo.spCL_ValidateBooking @AppointmentID=NULL,@EmployeeID=@EmployeeID,
    @AppointmentDate=@BookingDate,@StartTime=@BookingStart,@EndTime=@BookingEnd;
  INSERT dbo.SessionFollowUp(AssessmentID,TargetDate,FollowUpStatus,ActionRequired,
   OriginalAppointmentID,FollowUpNumber,ScheduledStartAt,ScheduledEndAt)
  VALUES (@AssessmentID,CONVERT(DATE,@ScheduledStartAt),''Pending'',@ActionRequired,
   @OriginalAppointmentID,@N,@ScheduledStartAt,@ScheduledEndAt);
  SET @NewFollowUpID=CONVERT(INT,SCOPE_IDENTITY());
  INSERT clauth.ManagedFollowUpResponsibility(FollowUpId,CaseId,CurrentOwner)
    SELECT @NewFollowUpID,@OriginalAppointmentID,@EmployeeID
    WHERE EXISTS(SELECT 1 FROM clauth.CaseResponsibility WITH(HOLDLOCK) WHERE CaseId=@OriginalAppointmentID);

  INSERT dbo.Notification(IDNumber,Content,[Timestamp],NotificationStatus)
    VALUES (@IDNumber,CONCAT(''Follow-up counseling #'',@N,'' scheduled for '',CONVERT(VARCHAR(19),@ScheduledStartAt,120),''.''),GETDATE(),0);
  COMMIT TRANSACTION;
 END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK TRANSACTION;THROW;END CATCH;
END;
');
IF HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_FollowUp_Create')),CHAR(13),''))<>0x0f722a6b119e8e733388d9845e4ea25dc0c71ad1f02a1efb4c37538fb72fe6bf
    THROW 56438,'Revised definition differs for spCL_FollowUp_Create.',1;
