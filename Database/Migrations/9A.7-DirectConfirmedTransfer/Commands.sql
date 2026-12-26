CREATE PROCEDURE clauth.ExecuteDirectConfirmedTransfer
    @Appointment int,@Actor uniqueidentifier,@Session uniqueidentifier,@Request uniqueidentifier,
    @Source varchar(7),@Destination varchar(7),@Expected char(64),@Year date,@Department varchar(10),
    @Day date,@Reason varchar(32),@Apply bit,@Preview uniqueidentifier=NULL,@Digest binary(32)=NULL
AS
BEGIN
    SET NOCOUNT ON;
    IF @Appointment IS NULL OR @Appointment<=0 OR @Actor IS NULL OR @Session IS NULL OR @Request IS NULL
       OR @Source IS NULL OR DATALENGTH(@Source)<>7 OR @Source COLLATE Latin1_General_100_BIN2 LIKE '%[^A-Z0-9]%'
       OR @Destination IS NULL OR DATALENGTH(@Destination)<>7 OR @Destination COLLATE Latin1_General_100_BIN2 LIKE '%[^A-Z0-9]%'
       OR @Source=@Destination OR @Destination='EMP0307' OR @Expected IS NULL
       OR @Expected COLLATE Latin1_General_100_BIN2 LIKE '%[^A-F0-9]%'
       OR @Year IS NULL OR MONTH(@Year)<>8 OR DAY(@Year)<>1 OR YEAR(@Year) NOT BETWEEN 2000 AND 2197
       OR @Day IS NULL OR @Day<@Year OR @Day>=DATEADD(year,1,@Year) OR @Department IS NULL
       OR @Department COLLATE Latin1_General_100_BIN2 NOT IN ('SHAS','SACE','SECAP','SABH','BES')
       OR @Reason IS NULL OR @Reason COLLATE Latin1_General_100_BIN2 NOT IN ('COUNSELOR_UNAVAILABLE','WORKLOAD_BALANCING',
           'STAFF_REASSIGNMENT','COUNSELOR_DEPARTURE','COVERAGE_CHANGE','ADMINISTRATIVE_CORRECTION') OR @Apply IS NULL
        THROW 56542,'Invalid direct transfer request.',1;
    IF @@TRANCOUNT=0 OR XACT_STATE()<>1 OR NOT EXISTS(
       SELECT 1 FROM sys.dm_exec_sessions WHERE session_id=@@SPID AND transaction_isolation_level=4)
       OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction')<>'Exclusive'
        THROW 56531,'Direct transfer requires the exclusive serializable scope transaction.',1;

    -- A final write error must doom the entire transaction even if a caller catches it.
    -- Read-only destination trials retain their existing recoverable-conflict semantics.
    IF @Apply=1 SET XACT_ABORT ON;

    -- Only the protected server command can enter the final branch. The caller consumes
    -- the ERP password/passkey proof first; the persisted preview binds the exact inputs here.
    DECLARE @previewDeadline datetime2(7);
    IF @Apply=1
    BEGIN
        SELECT @previewDeadline=p.ExpiresUtc FROM clauth.DirectorPreview p WITH(HOLDLOCK)
        WHERE p.PreviewId=@Preview AND p.AccountId=@Actor AND p.SessionId=@Session AND p.RequestId=@Request
          AND p.Operation='execute_confirmed_transfer' AND p.Digest=@Digest
          AND p.Target=LOWER(CONVERT(varchar(36),@Request)) AND p.ExpiresUtc>SYSUTCDATETIME()
          AND JSON_VALUE(p.CommandJson,'$.operation')='execute_confirmed_transfer'
          AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(p.CommandJson,'$.requestId'))=@Request
          AND TRY_CONVERT(int,JSON_VALUE(p.CommandJson,'$.id'))=@Appointment
          AND JSON_VALUE(p.CommandJson,'$.employeeId') COLLATE Latin1_General_100_BIN2=@Source
          AND JSON_VALUE(p.CommandJson,'$.destination') COLLATE Latin1_General_100_BIN2=@Destination
          AND JSON_VALUE(p.CommandJson,'$.department') COLLATE Latin1_General_100_BIN2=@Department
          AND TRY_CONVERT(int,JSON_VALUE(p.CommandJson,'$.year'))=YEAR(@Year)
          AND JSON_VALUE(p.CommandJson,'$.from')=CONVERT(char(10),@Day,23)
          AND JSON_VALUE(p.CommandJson,'$.expectedVersion') COLLATE Latin1_General_100_BIN2=@Expected
          AND JSON_VALUE(p.CommandJson,'$.reason') COLLATE Latin1_General_100_BIN2=@Reason;
        IF @previewDeadline IS NULL THROW 56547,'The exact protected transfer preview is unavailable.',1;
        -- Replays are authorized and recovered by the Director preview/command path before
        -- stale booking validation; the SQL mutation never writes a second receipt.
        IF EXISTS(SELECT 1 FROM clauth.DirectorCommandReceipt WITH(HOLDLOCK) WHERE AccountId=@Actor AND RequestId=@Request)
            THROW 56547,'The transfer request already has a receipt.',1;
    END;

    EXEC clauth.LockConfirmedTransfer @Appointment,@Source,@Destination,@Day;
    DECLARE @start time(0),@end time(0),@student varchar(7),@studentAccount uniqueidentifier,@previousName nvarchar(250),@newName nvarchar(250),
        @startAt datetime2(7),@outcome varchar(11),@validUntil datetime2(7);
    SELECT @start=a.StartTime,@end=a.EndTime,@student=e.StudentId,@studentAccount=e.StudentAccount
    FROM dbo.Appointment a WITH(UPDLOCK,HOLDLOCK)
    JOIN clauth.AppointmentScopeEvidence e WITH(HOLDLOCK) ON e.AppointmentId=a.AppointmentID
    WHERE a.AppointmentID=@Appointment AND a.EmployeeID=@Source AND a.AppointmentDate=@Day
      AND a.AppointmentTypeID=1 AND a.AppointmentStatusID=2 AND a.AttendanceStatusID=1
      AND a.AppointmentTime=a.StartTime AND e.SchoolYear=@Year AND e.Department=@Department;
    SET @startAt=DATEADD(second,DATEDIFF(second,CONVERT(time(0),'00:00'),@start),CONVERT(datetime2(7),@Day));
    IF @startAt IS NULL OR @end IS NULL OR @start>=@end OR @student IS NULL
       OR @studentAccount IS NULL OR @startAt<=DATEADD(hour,8,SYSUTCDATETIME())
       OR EXISTS(SELECT 1 FROM clauth.ConfirmedTransferHasConflict(@Appointment,DATEADD(hour,8,SYSUTCDATETIME())) WHERE HasConflict=1)
       OR EXISTS(SELECT 1 FROM clauth.ConfirmedTransferProposal WITH(HOLDLOCK)
           WHERE AppointmentId=@Appointment AND State IN ('AwaitingCounselor','AwaitingStudent'))
        THROW 56544,'The confirmed booking is no longer eligible for transfer.',1;

    -- Both counselor/day locks and the appointment lock protect this exact interval.
    -- Preview does not insert a booking, hold, workflow row, owner event or notice.
    EXEC dbo.spCL_ValidateBooking NULL,@Destination,@Day,@start,@end;
    EXEC clauth.CheckDirectConfirmedTransferAuthority @Appointment,@Actor,@Session,@Source,@Destination,
         @Year,@Department,@Day,@Expected,@start,@end,@outcome OUTPUT,@validUntil OUTPUT;
    IF @outcome='Unavailable' OR XACT_STATE()<>1 THROW 56543,'Direct transfer authority unavailable.',1;
    IF @outcome<>'Valid' OR @validUntil IS NULL OR @validUntil<=SYSUTCDATETIME()
        OR @startAt<=DATEADD(hour,8,SYSUTCDATETIME())
        THROW 56544,'Transfer authority, version or appointment start no longer matches.',1;
    IF @Apply=0 RETURN;

    SELECT @previousName=CONCAT(FirstName,' ',LastName) FROM dbo.Counselor WITH(HOLDLOCK) WHERE EmployeeID=@Source;
    SELECT @newName=CONCAT(FirstName,' ',LastName) FROM dbo.Counselor WITH(HOLDLOCK) WHERE EmployeeID=@Destination;
    IF @previousName IS NULL OR @newName IS NULL THROW 56544,'Counselor identity evidence unavailable.',1;

    UPDATE dbo.Appointment SET EmployeeID=@Destination
    WHERE AppointmentID=@Appointment AND EmployeeID=@Source AND AppointmentTypeID=1
      AND AppointmentStatusID=2 AND AttendanceStatusID=1 AND AppointmentDate=@Day AND StartTime=@start AND EndTime=@end AND AppointmentTime=@start
      AND @startAt>DATEADD(hour,8,SYSUTCDATETIME()) AND @previewDeadline>SYSUTCDATETIME()
      AND @validUntil>SYSUTCDATETIME();
    IF @@ROWCOUNT<>1 THROW 56544,'The booking or authorization changed before transfer.',1;

    DECLARE @now datetime2(7)=SYSUTCDATETIME(),@transfer uniqueidentifier=NEWID(),@ownerEvent bigint,
        @version char(64),@result nvarchar(1000),@change nvarchar(1500),@requestTarget varchar(36)=LOWER(CONVERT(varchar(36),@Request));
    INSERT clauth.AppointmentOwnerEvent(AppointmentId,AccountId,RequestId,PreviousOwner,NewOwner,OccurredUtc)
    VALUES(@Appointment,@Actor,@Request,@Source,@Destination,@now);
    SET @ownerEvent=CONVERT(bigint,SCOPE_IDENTITY());
    -- Same R4A version formula, including the just-appended operational owner event.
    SELECT @version=CONVERT(char(64),HASHBYTES('SHA2_256',CONCAT(a.AppointmentID,'|',e.EnrollmentId,'|',a.IDNumber,'|',
        COALESCE(a.EmployeeID,'-'),'|',a.AppointmentStatusID,'|',a.AttendanceStatusID,'|',
        CONVERT(char(10),a.AppointmentDate,23),'|',CONVERT(char(8),a.StartTime,108),'|',CONVERT(char(8),a.EndTime,108),'|',
        CONVERT(char(8),a.AppointmentTime,108),'|',@ownerEvent)),2)
    FROM dbo.Appointment a JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=a.AppointmentID
    WHERE a.AppointmentID=@Appointment;
    IF @version IS NULL THROW 56543,'Committed booking version unavailable.',1;
    INSERT clauth.DirectConfirmedTransfer(TransferId,AppointmentId,OwnerEventId,DirectorAccount,DirectorSession,RequestId,
        PreviousOwner,NewOwner,PreviousCounselorName,NewCounselorName,SchoolYear,Department,AppointmentDate,
        StartTime,EndTime,ExpectedVersion,Version,ReasonCode,OccurredUtc)
    VALUES(@transfer,@Appointment,@ownerEvent,@Actor,@Session,@Request,@Source,@Destination,@previousName,@newName,@Year,
        @Department,@Day,@start,@end,@Expected,@version,@Reason,@now);
    INSERT clauth.DirectConfirmedTransferNotice(TransferId,Audience,Recipient,StudentAccount)
    VALUES(@transfer,'student',@student,@studentAccount),(@transfer,'counselor',@Source,NULL),(@transfer,'counselor',@Destination,NULL);
    IF @@ROWCOUNT<>3 THROW 56543,'All three durable transfer notices are required.',1;

    SET @result=(SELECT LOWER(CONVERT(char(36),@Request)) requestId,@Appointment affectedId,
        LOWER(CONVERT(char(36),@transfer)) transferId,'Committed' outcome,@Source previousOwner,@Destination newOwner,
        CONVERT(char(10),@Day,23)+'T00:00:00' appointmentDate,CONVERT(char(8),@start,108) startTime,
        CONVERT(char(8),@end,108) endTime,'Confirmed' appointmentStatus,@version version,
        CONVERT(varchar(33),@now,126)+'Z' occurredUtc FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);
    SET @change=(SELECT @Appointment affected,@Source employeeId,@Destination destination,
        CONVERT(char(10),@Day,23) [from],@Appointment predecessor,@Expected previousVersion,@version committedVersion,
        LOWER(CONVERT(char(36),@transfer)) transferId FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);
    EXEC clauth.SaveDirectorReceipt @Account=@Actor,@RequestId=@Request,@Digest=@Digest,@result=@result,
         @Session=@Session,@Operation='execute_confirmed_transfer',@Department=@Department,@schoolYear=@Year,
         @Reason=@Reason,@Target=@requestTarget,@change=@change;
    SELECT @result ResultJson;
END;
