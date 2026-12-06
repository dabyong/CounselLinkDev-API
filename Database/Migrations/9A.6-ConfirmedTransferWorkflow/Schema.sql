ALTER TABLE clauth.ConfirmedTransferProposal ADD ReasonCode varchar(32) NOT NULL
    CONSTRAINT DF_CLConfirmedTransfer_Reason DEFAULT 'ADMINISTRATIVE_CORRECTION',
    Revision rowversion;
CREATE TABLE clauth.ConfirmedTransferEvent
(
    EventId bigint IDENTITY CONSTRAINT PK_CLConfirmedTransferEvent PRIMARY KEY,
    ProposalId uniqueidentifier NOT NULL REFERENCES clauth.ConfirmedTransferProposal(ProposalId),
    Transition varchar(20) NOT NULL,
    ActorAccount uniqueidentifier NULL,
    RequestId uniqueidentifier NULL,
    Action varchar(20) NULL,
    RequestVersion binary(8) NULL,
    ResultVersion binary(8) NOT NULL,
    ReasonCode varchar(32) NULL,
    OccurredUtc datetime2(7) NOT NULL,
    CONSTRAINT UQ_CLConfirmedTransferEvent_Transition UNIQUE(ProposalId,Transition)
);
CREATE UNIQUE INDEX UX_CLConfirmedTransferEvent_Request ON clauth.ConfirmedTransferEvent(ActorAccount,RequestId)
    WHERE RequestId IS NOT NULL;
CREATE TABLE clauth.ConfirmedTransferNotice
(
    NoticeId bigint IDENTITY CONSTRAINT PK_CLConfirmedTransferNotice PRIMARY KEY,
    EventId bigint NOT NULL REFERENCES clauth.ConfirmedTransferEvent(EventId),
    Audience varchar(12) NOT NULL,
    Recipient varchar(7) NOT NULL,
    CONSTRAINT CK_CLConfirmedTransferNotice_Audience CHECK(Audience IN ('student','counselor')),
    CONSTRAINT UQ_CLConfirmedTransferNotice_Recipient UNIQUE(EventId,Audience,Recipient)
);
CREATE INDEX IX_CLConfirmedTransferNotice_Inbox ON clauth.ConfirmedTransferNotice(Audience,Recipient,NoticeId);
GO
CREATE FUNCTION clauth.ConfirmedTransferHasConflict(@Appointment int,@NowPh datetime2(7))
RETURNS TABLE AS RETURN
(
    SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.fnCL_ActiveV2Reservations(@NowPh)
        WHERE AppointmentId=@Appointment)
        OR EXISTS(SELECT 1 FROM dbo.AppointmentSchedule WHERE AppointmentId=@Appointment AND IsAcceptedByStudent=0)
        OR EXISTS(SELECT 1 FROM dbo.Appointment WHERE AppointmentId=@Appointment
            AND (InitialAppointmentId IS NOT NULL OR ParentAppointmentId IS NOT NULL)
            OR InitialAppointmentId=@Appointment OR ParentAppointmentId=@Appointment)
        OR EXISTS(SELECT 1 FROM dbo.CounselingSession WHERE AppointmentId=@Appointment)
        OR EXISTS(SELECT 1 FROM dbo.ClinicalCompletionRequest WHERE AppointmentId=@Appointment)
        OR EXISTS(SELECT 1 FROM dbo.SessionFollowUp WHERE OriginalAppointmentId=@Appointment OR FollowUpAppointmentId=@Appointment)
        OR EXISTS(SELECT 1 FROM clauth.CaseResponsibility WHERE CaseId=@Appointment)
        OR EXISTS(SELECT 1 FROM clauth.ClinicalHandoff WHERE CaseId=@Appointment)
        THEN 1 ELSE 0 END) AS HasConflict
);
GO
CREATE PROCEDURE clauth.AppendConfirmedTransferEvent
    @Proposal uniqueidentifier,@State varchar(20),@Actor uniqueidentifier=NULL,@Request uniqueidentifier=NULL,
    @Action varchar(20)=NULL,@Version binary(8)=NULL,@Reason varchar(32)=NULL
AS
BEGIN
    SET NOCOUNT ON;
    INSERT clauth.ConfirmedTransferEvent(ProposalId,Transition,ActorAccount,RequestId,Action,RequestVersion,ResultVersion,
        ReasonCode,OccurredUtc)
    SELECT ProposalId,@State,@Actor,@Request,@Action,@Version,Revision,@Reason,SYSUTCDATETIME()
    FROM clauth.ConfirmedTransferProposal WHERE ProposalId=@Proposal;
    DECLARE @event bigint=CONVERT(bigint,SCOPE_IDENTITY());
    INSERT clauth.ConfirmedTransferNotice(EventId,Audience,Recipient)
    SELECT @event, recipients.Audience,recipients.Recipient
    FROM clauth.ConfirmedTransferProposal p JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=p.AppointmentId
    CROSS APPLY(VALUES('student',e.StudentId),('counselor',p.Destination),('counselor',p.CurrentOwner)) recipients(Audience,Recipient)
    WHERE p.ProposalId=@Proposal AND (@State<>'AwaitingStudent' OR recipients.Audience='student'
        OR recipients.Recipient=p.Destination);
END;
GO
CREATE PROCEDURE clauth.LockConfirmedTransfer
    @Appointment int,@Source varchar(7),@Destination varchar(7),@Day date
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT=0 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction')<>'Exclusive'
       OR NOT EXISTS(SELECT 1 FROM sys.dm_exec_sessions WHERE session_id=@@SPID AND transaction_isolation_level=4)
        THROW 56531,'Confirmed transfer requires an exclusive serializable scope transaction.',1;
    DECLARE @first varchar(7)=CASE WHEN @Source COLLATE Latin1_General_100_BIN2<@Destination COLLATE Latin1_General_100_BIN2
        THEN @Source ELSE @Destination END,@second varchar(7),@status int,
        @key nvarchar(255)=CONCAT('CLRescheduleV2:',@Appointment);
    SET @second=CASE WHEN @first=@Source THEN @Destination ELSE @Source END;
    EXEC dbo.spCL_LockCounselorDays @first,@Day;
    EXEC dbo.spCL_LockCounselorDays @second,@Day;
    EXEC @status=sys.sp_getapplock @Resource=@key,@LockMode='Exclusive',@LockOwner='Transaction',
        @DbPrincipal='public',@LockTimeout=8000;
    IF @status<0 THROW 56539,'Confirmed transfer lock unavailable.',1;
END;
