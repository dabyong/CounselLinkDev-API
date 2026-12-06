CREATE PROCEDURE clauth.CreateConfirmedTransfer
    @Appointment int,@Actor uniqueidentifier,@Request uniqueidentifier,@Source varchar(7),@Destination varchar(7),
    @Expected char(64),@Year date,@Department varchar(10),@Day date,@Reason varchar(32),@Apply bit
AS
BEGIN
    SET NOCOUNT ON;
    IF @Reason NOT IN ('COUNSELOR_UNAVAILABLE','WORKLOAD_BALANCING','STAFF_REASSIGNMENT','COUNSELOR_DEPARTURE',
        'COVERAGE_CHANGE','ADMINISTRATIVE_CORRECTION') OR @Source=@Destination
        THROW 56542,'Invalid confirmed transfer request.',1;
    SAVE TRANSACTION review_transfer;
    EXEC clauth.LockConfirmedTransfer @Appointment,@Source,@Destination,@Day;
    DECLARE @start time(0),@end time(0),@now datetime2(7)=SYSUTCDATETIME(),@expires datetime2(7),
        @open uniqueidentifier,@id uniqueidentifier=NEWID(),@outcome varchar(11);
    SELECT @start=StartTime,@end=EndTime FROM dbo.Appointment WITH(UPDLOCK,HOLDLOCK)
    WHERE AppointmentID=@Appointment AND EmployeeID=@Source AND AppointmentDate=@Day
      AND AppointmentTypeID=1 AND AppointmentStatusID=2 AND AttendanceStatusID=1;
    SET @expires=DATEADD(second,DATEDIFF(second,CONVERT(time(0),'00:00'),@start),DATEADD(hour,-8,CONVERT(datetime2(7),@Day)));
    IF @expires IS NULL OR @end IS NULL OR @start>=@end OR @expires<=@now
       OR EXISTS(SELECT 1 FROM clauth.ConfirmedTransferHasConflict(@Appointment,DATEADD(hour,8,@now)) WHERE HasConflict=1)
        THROW 56544,'Appointment is no longer eligible for transfer.',1;
    SELECT @open=ProposalId FROM clauth.ConfirmedTransferProposal WITH(UPDLOCK,HOLDLOCK)
    WHERE AppointmentId=@Appointment AND State IN ('AwaitingCounselor','AwaitingStudent');
    IF @open IS NOT NULL
    BEGIN
        UPDATE clauth.ConfirmedTransferProposal SET State='Expired' WHERE ProposalId=@open AND ExpiresUtc<=@now;
        IF @@ROWCOUNT=0 THROW 56545,'A live proposal already exists.',1;
        EXEC clauth.AppendConfirmedTransferEvent @open,'Expired';
    END;
    EXEC dbo.spCL_ValidateBooking @Appointment,@Destination,@Day,@start,@end;
    SET @now=SYSUTCDATETIME();
    IF @expires<=@now THROW 56544,'The appointment has already started.',1;
    IF @expires>DATEADD(hour,24,@now) SET @expires=DATEADD(hour,24,@now);
    INSERT clauth.ConfirmedTransferProposal(ProposalId,RequestId,AppointmentId,DirectorAccount,CurrentOwner,Destination,
        ExpectedVersion,SchoolYear,Department,AppointmentDate,StartTime,EndTime,CreatedUtc,ExpiresUtc,State,ReasonCode)
    VALUES(@id,@Request,@Appointment,@Actor,@Source,@Destination,@Expected,@Year,@Department,@Day,@start,@end,
        @now,@expires,'AwaitingCounselor',@Reason);
    EXEC clauth.CheckConfirmedTransferAuthority @id,@outcome OUTPUT;
    IF @outcome='Unavailable' OR XACT_STATE()<>1 THROW 56543,'Transfer authority unavailable.',1;
    IF @outcome<>'Valid' OR @expires<=SYSUTCDATETIME() THROW 56544,'Transfer authority or version no longer matches.',1;
    IF @Apply=1 EXEC clauth.AppendConfirmedTransferEvent @id,'AwaitingCounselor',@Actor,@Request,'create',NULL,@Reason;
    ELSE ROLLBACK TRANSACTION review_transfer;
END;
GO
CREATE PROCEDURE clauth.DecideConfirmedTransfer
    @Proposal uniqueidentifier,@Action varchar(20),@Actor uniqueidentifier=NULL,@Identity varchar(7)=NULL,
    @Request uniqueidentifier=NULL,@Version binary(8)=NULL,@Reason varchar(32)=NULL,@Apply bit=1,
    @Year date=NULL,@Department varchar(10)=NULL,@RequestedAppointment int=NULL
AS
BEGIN
    SET NOCOUNT ON;
    IF @Action NOT IN('counselor_accept','counselor_decline','counselor_withdraw','student_accept','student_decline',
        'director_withdraw','reconcile') THROW 56542,'Unsupported confirmed transfer action.',1;
    DECLARE @appointment int,@source varchar(7),@target varchar(7),@studentAccount uniqueidentifier,
        @day date,@start time(0),@end time(0),@expires datetime2(7),@state varchar(20),@rev binary(8),@next varchar(20),
        @disposition varchar(11),@now datetime2(7),@previous varchar(20),@previousVersion binary(8),
        @previousProposal uniqueidentifier,@eventVersion binary(8),@eventAt datetime2(7);
    SELECT @appointment=p.AppointmentId,@source=p.CurrentOwner,@target=p.Destination,@day=p.AppointmentDate,
        @start=p.StartTime,@end=p.EndTime,@studentAccount=e.StudentAccount
    FROM clauth.ConfirmedTransferProposal p JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=p.AppointmentId
    WHERE p.ProposalId=@Proposal AND (@Action<>'director_withdraw' OR
        (p.SchoolYear=@Year AND p.Department=@Department AND p.AppointmentId=@RequestedAppointment));
    IF @appointment IS NULL OR (@Action LIKE 'student[_]%' AND (@Actor IS NULL OR @Actor<>@studentAccount))
       OR (@Action LIKE 'counselor[_]%' AND (@Actor IS NULL OR @Identity IS NULL OR @Identity<>@target))
        THROW 56546,'Transfer proposal not found.',1;
    IF @Action='director_withdraw' AND (@Actor IS NULL OR @Reason IS NULL OR
        @Reason NOT IN ('ADMINISTRATIVE_WITHDRAWAL','PROPOSAL_CORRECTION'))
        THROW 56542,'Invalid confirmed transfer withdrawal.',1;
    IF @Action<>'reconcile' AND (@Request IS NULL OR @Version IS NULL)
        THROW 56542,'Transfer decision requires an exact request and version.',1;

    EXEC clauth.LockConfirmedTransfer @appointment,@source,@target,@day;
    SELECT @previous=Action,@previousVersion=RequestVersion,@previousProposal=ProposalId,
        @next=Transition,@eventVersion=ResultVersion,@eventAt=OccurredUtc
    FROM clauth.ConfirmedTransferEvent WITH(HOLDLOCK) WHERE ActorAccount=@Actor AND RequestId=@Request;
    IF @previousProposal IS NOT NULL
    BEGIN
        IF @previousProposal<>@Proposal OR @previous<>@Action OR @previousVersion IS NULL OR @previousVersion<>@Version
            THROW 56547,'Transfer request identifier already used.',1;
        SELECT @Proposal AS ProposalId,@next AS State,CONVERT(char(16),@eventVersion,2) AS Version,@eventAt AS OccurredUtc;
        RETURN;
    END;
    SELECT @state=State,@rev=Revision,@expires=ExpiresUtc FROM clauth.ConfirmedTransferProposal WITH(UPDLOCK,HOLDLOCK)
        WHERE ProposalId=@Proposal;
    SET @now=SYSUTCDATETIME();
    IF @state NOT IN ('AwaitingCounselor','AwaitingStudent')
    BEGIN
        IF @Action='reconcile' RETURN;
        THROW 56548,'The transfer proposal is already closed.',1;
    END;
    IF @Action<>'reconcile' AND @Version<>@rev THROW 56547,'The transfer proposal version changed.',1;
    IF @expires<=@now SET @next='Expired';
    ELSE IF @Action='director_withdraw' SET @next='Withdrawn';
    ELSE
    BEGIN
        IF @Action IN ('student_accept','student_decline','counselor_withdraw') AND @state<>'AwaitingStudent'
           OR @Action IN ('counselor_accept','counselor_decline') AND @state<>'AwaitingCounselor'
            THROW 56548,'This transfer decision is not actionable.',1;
        EXEC clauth.CheckConfirmedTransferAuthority @Proposal,@disposition OUTPUT;
        IF @disposition='Unavailable' OR XACT_STATE()<>1 THROW 56543,'Transfer authority unavailable.',1;
        IF @disposition<>'Valid' OR EXISTS(SELECT 1 FROM clauth.ConfirmedTransferHasConflict(@appointment,DATEADD(hour,8,@now))
            WHERE HasConflict=1) SET @next='Invalidated';
        ELSE SET @next=CASE @Action WHEN 'counselor_accept' THEN 'AwaitingStudent' WHEN 'counselor_decline' THEN 'Declined'
            WHEN 'counselor_withdraw' THEN 'Withdrawn' WHEN 'student_decline' THEN 'Declined' WHEN 'student_accept' THEN 'Committed' END;
    END;
    IF @expires<=SYSUTCDATETIME() SET @next='Expired';
    IF @next IS NULL RETURN;
    IF @Apply=0
    BEGIN
        IF @next='Expired' THROW 56548,'The transfer proposal expired.',1;
        RETURN;
    END;
    UPDATE clauth.ConfirmedTransferProposal SET State=@next WHERE ProposalId=@Proposal;
    IF @next='Committed'
    BEGIN
        -- Both counselor/day locks remain held while this transaction substitutes the booking for its own hold.
        BEGIN TRY
            EXEC dbo.spCL_ValidateBooking @appointment,@target,@day,@start,@end;
        END TRY
        BEGIN CATCH
            IF ERROR_NUMBER() NOT IN (51909,51912,51915,51916,51917,51918,51919,52021) OR XACT_STATE()<>1 THROW;
            SET @next=CASE WHEN @expires<=SYSUTCDATETIME() THEN 'Expired' ELSE 'Invalidated' END;
        END CATCH;
        IF @expires<=SYSUTCDATETIME() SET @next='Expired';
        IF @next='Committed'
        BEGIN
            UPDATE dbo.Appointment SET EmployeeID=@target WHERE AppointmentID=@appointment AND EmployeeID=@source
                AND AppointmentStatusID=2 AND AttendanceStatusID=1 AND AppointmentTypeID=1
                AND AppointmentDate=@day AND StartTime=@start AND EndTime=@end AND @expires>SYSUTCDATETIME();
            IF @@ROWCOUNT=0 THROW 56544,'The original booking or proposal deadline changed.',1;
            INSERT clauth.AppointmentOwnerEvent(AppointmentId,AccountId,RequestId,PreviousOwner,NewOwner,OccurredUtc)
            VALUES(@appointment,@Actor,@Request,@source,@target,SYSUTCDATETIME());
        END
        ELSE UPDATE clauth.ConfirmedTransferProposal SET State=@next WHERE ProposalId=@Proposal;
    END;
    IF @next='Invalidated' SET @Reason='TRANSFER_CONDITIONS_CHANGED';
    EXEC clauth.AppendConfirmedTransferEvent @Proposal,@next,@Actor,@Request,@Action,@Version,@Reason;
    SELECT p.ProposalId,p.State,CONVERT(char(16),CONVERT(binary(8),p.Revision),2) AS Version,e.OccurredUtc
    FROM clauth.ConfirmedTransferProposal p JOIN clauth.ConfirmedTransferEvent e ON e.ProposalId=p.ProposalId
    WHERE p.ProposalId=@Proposal AND e.Transition=@next;
END;
