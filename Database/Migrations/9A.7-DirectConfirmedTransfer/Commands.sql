CREATE PROCEDURE clauth.ExecuteConfirmedTransfer
    @Appointment int,@Actor uniqueidentifier,@Request uniqueidentifier,
    @Source varchar(7),@Destination varchar(7),@Expected char(64),@Year date,@Department varchar(10),
    @Day date,@Reason varchar(32),@Apply bit
AS
BEGIN
    SET NOCOUNT ON;
    IF @Appointment IS NULL OR @Appointment<=0 OR @Actor IS NULL OR @Request IS NULL
        OR @Source IS NULL OR @Destination IS NULL OR @Source=@Destination
        OR @Expected IS NULL OR LEN(@Expected)<>64 OR @Expected COLLATE Latin1_General_100_BIN2 LIKE '%[^0-9A-F]%'
        OR @Year IS NULL OR @Department IS NULL OR @Day IS NULL OR @Apply IS NULL
        OR @Reason IS NULL OR @Reason COLLATE Latin1_General_100_BIN2 NOT IN
            ('COUNSELOR_UNAVAILABLE','WORKLOAD_BALANCING','STAFF_REASSIGNMENT','COUNSELOR_DEPARTURE',
             'COVERAGE_CHANGE','ADMINISTRATIVE_CORRECTION')
        THROW 56542,'Invalid confirmed transfer command.',1;
    EXEC clauth.LockConfirmedTransfer @Appointment,@Source,@Destination,@Day;

    DECLARE @start time(0),@end time(0),@startsUtc datetime2(7),@outcome varchar(11),@occurred datetime2(7);
    SELECT @start=StartTime,@end=EndTime FROM dbo.Appointment WITH(UPDLOCK,HOLDLOCK)
        WHERE AppointmentID=@Appointment AND EmployeeID=@Source AND AppointmentDate=@Day
          AND AppointmentTypeID=1 AND AppointmentStatusID=2 AND AttendanceStatusID=1 AND AppointmentTime=StartTime;
    SET @startsUtc=DATEADD(second,DATEDIFF(second,CONVERT(time(0),'00:00'),@start),
        DATEADD(hour,-8,CONVERT(datetime2(7),@Day)));
    IF @start IS NULL OR @end IS NULL OR @end<=@start OR @startsUtc<=SYSUTCDATETIME()
        THROW 56544,'The appointment is no longer eligible.',1;

    EXEC clauth.CheckDirectConfirmedTransferAuthority @Appointment,@Actor,@Source,@Destination,
        @Year,@Department,@Day,@Expected,@start,@end,@outcome OUTPUT;
    IF ISNULL(@outcome,'Unavailable')='Unavailable' OR XACT_STATE()<>1
        THROW 56543,'Transfer authority unavailable.',1;
    IF @outcome<>'Valid' THROW 56547,'Verified transfer conditions changed.',1;
    IF EXISTS(SELECT 1 FROM clauth.ConfirmedTransferHasConflict(@Appointment,DATEADD(hour,8,SYSUTCDATETIME()))
        WHERE HasConflict=1) THROW 56544,'The appointment has an existing workflow or clinical dependency.',1;
    EXEC dbo.spCL_ValidateBooking NULL,@Destination,@Day,@start,@end;
    IF @startsUtc<=SYSUTCDATETIME() THROW 56544,'The appointment already started.',1;
    IF @Apply=0 RETURN;

    SET @occurred=SYSUTCDATETIME();
    UPDATE dbo.Appointment SET EmployeeID=@Destination
        WHERE AppointmentID=@Appointment AND EmployeeID=@Source AND AppointmentDate=@Day
          AND AppointmentTypeID=1 AND AppointmentStatusID=2 AND AttendanceStatusID=1
          AND StartTime=@start AND EndTime=@end AND AppointmentTime=@start AND @startsUtc>SYSUTCDATETIME();
    IF @@ROWCOUNT<>1 THROW 56544,'The original booking or exact start boundary changed.',1;

    INSERT clauth.AppointmentOwnerEvent(AppointmentId,AccountId,RequestId,PreviousOwner,NewOwner,OccurredUtc)
        VALUES(@Appointment,@Actor,@Request,@Source,@Destination,@occurred);
    DECLARE @ownerEvent bigint=CONVERT(bigint,SCOPE_IDENTITY()),@transfer uniqueidentifier=NEWID(),@version char(64);
    SELECT @version=CONVERT(char(64),HASHBYTES('SHA2_256',CONCAT(a.AppointmentID,'|',e.EnrollmentId,'|',
        a.IDNumber,'|',a.EmployeeID,'|',a.AppointmentStatusID,'|',a.AttendanceStatusID,'|',
        CONVERT(char(10),a.AppointmentDate,23),'|',CONVERT(char(8),a.StartTime,108),'|',
        CONVERT(char(8),a.EndTime,108),'|',CONVERT(char(8),a.AppointmentTime,108),'|',@ownerEvent)),2)
    FROM dbo.Appointment a JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=a.AppointmentID
    WHERE a.AppointmentID=@Appointment;
    INSERT clauth.DirectConfirmedTransfer(TransferId,RequestId,DirectorAccount,AppointmentId,PreviousOwner,NewOwner,
        SchoolYear,Department,AppointmentDate,StartTime,EndTime,PreviousVersion,Version,ReasonCode,OccurredUtc)
        VALUES(@transfer,@Request,@Actor,@Appointment,@Source,@Destination,@Year,@Department,@Day,
            @start,@end,@Expected,@version,@Reason,@occurred);
    INSERT clauth.DirectConfirmedTransferNotice(TransferId,Audience,Recipient,StudentAccount)
        SELECT @transfer,recipients.Audience,recipients.Recipient,recipients.StudentAccount
        FROM clauth.AppointmentScopeEvidence e
        CROSS APPLY(VALUES('student',e.StudentId,e.StudentAccount),
            ('counselor',@Source,NULL),('counselor',@Destination,NULL)) recipients(Audience,Recipient,StudentAccount)
        WHERE e.AppointmentId=@Appointment;
    IF @@ROWCOUNT<>3 THROW 56543,'Durable transfer notifications unavailable.',1;

    SELECT TransferId,RequestId,AppointmentId,PreviousOwner,NewOwner,AppointmentDate,StartTime,EndTime,Version,
        OccurredUtc,ReasonCode FROM clauth.DirectConfirmedTransfer WHERE TransferId=@transfer;
END;
