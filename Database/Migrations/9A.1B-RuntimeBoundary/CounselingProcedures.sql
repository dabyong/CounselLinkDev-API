-- Executed in the existing transactions, under caller-held application locks.
CREATE OR ALTER PROCEDURE clauth.WritePersonalCalendarRange
    @id varchar(7), @date date, @start time(0), @end time(0), @schoolYear date, @reason nvarchar(max), @available bit
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') NOT IN ('Shared','Exclusive')
        THROW 56481,'Required scheduling or scope lock unavailable.',1;
    IF APPLOCK_MODE('public',CONCAT('CLSlot:',UPPER(RTRIM(@id)),':',CONVERT(char(10),@date,23)),'Transaction') <> 'Exclusive'
        THROW 56481,'Required counselor day lock unavailable.',1;
    IF @start >= @end OR NOT EXISTS (
        SELECT 1 FROM clauth.EffectiveCounselorScope(@date)
        WHERE EmployeeID=@id AND SchoolYear=@schoolYear
    ) OR NOT EXISTS (
        SELECT 1 FROM clauth.SchedulePublishedRanges(@id,@date)
        WHERE StartTime=@start AND EndTime=@end
    ) THROW 56481,'Calendar scope or interval unavailable.',1;
    DECLARE @now datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME());
    DECLARE @startAt datetime2(0)=DATEADD(second,DATEDIFF(second,CAST('00:00' AS time),@start),CAST(@date AS datetime2(0)));
    DECLARE @endAt datetime2(0)=DATEADD(second,DATEDIFF(second,CAST('00:00' AS time),@end),CAST(@date AS datetime2(0)));
    IF @startAt<=@now OR EXISTS (
        SELECT 1 FROM clauth.ScheduleReservations(@id,@now)
        WHERE StartAt<@endAt AND EndAt>@startAt
          AND (Kind IN ('appointment','follow_up') OR @available=0 AND Kind IN ('legacy','proposal'))
    ) THROW 56481,'Calendar interval unavailable.',1;
    IF @available=0 AND NOT EXISTS (
        SELECT 1 FROM clauth.ScheduleCoverage(@id,@date,@start,@end)
        WHERE InOffice=1 AND HasCoverage=1 AND (
            IsDisabled=0 OR EXISTS (
                SELECT 1 FROM dbo.CounselorBlockedSlot
                WHERE EmployeeID=@id AND SlotDate=@date AND StartTime=@start AND EndTime=@end
            )
        )
    ) THROW 56481,'Calendar interval unavailable.',1;
    IF @available=0
    BEGIN
        IF NOT EXISTS (
            SELECT 1 FROM dbo.CounselorBlockedSlot
            WHERE EmployeeID = @id AND SlotDate = @date
              AND StartTime = @start AND EndTime = @end
        )
            INSERT INTO dbo.CounselorBlockedSlot
                (EmployeeID, SlotDate, StartTime, EndTime, Reason)
            VALUES (@id, @date, @start, @end, @reason);
        ELSE
            UPDATE dbo.CounselorBlockedSlot
            SET Reason = @reason, UpdatedAtUtc = SYSUTCDATETIME()
            WHERE EmployeeID = @id AND SlotDate = @date
              AND StartTime = @start AND EndTime = @end;
    END
    ELSE
    BEGIN
        DECLARE @RemovedBlocks TABLE (
            StartTime TIME(0) NOT NULL,
            EndTime TIME(0) NOT NULL,
            Reason NVARCHAR(MAX) NULL
        );

        DELETE FROM dbo.CounselorBlockedSlot
        OUTPUT DELETED.StartTime, DELETED.EndTime, DELETED.Reason
            INTO @RemovedBlocks (StartTime, EndTime, Reason)
        WHERE EmployeeID = @id
          AND SlotDate = @date
          AND StartTime < @end
          AND EndTime > @start;

        INSERT INTO dbo.CounselorBlockedSlot
            (EmployeeID, SlotDate, StartTime, EndTime, Reason)
        SELECT @id, @date, StartTime, @start, Reason
        FROM @RemovedBlocks
        WHERE StartTime < @start;

        INSERT INTO dbo.CounselorBlockedSlot
            (EmployeeID, SlotDate, StartTime, EndTime, Reason)
        SELECT @id, @date, @end, EndTime, Reason
        FROM @RemovedBlocks
        WHERE EndTime > @end;

        DECLARE @RemovedDisabled TABLE (
            SchoolYear DATE NOT NULL,
            StartTime TIME(0) NOT NULL,
            EndTime TIME(0) NOT NULL
        );

        DELETE FROM dbo.CounselorSchedule
        OUTPUT DELETED.SchoolYear, DELETED.StartTime, DELETED.EndTime
            INTO @RemovedDisabled (SchoolYear, StartTime, EndTime)
        WHERE EmployeeID = @id
          AND ScheduleDay = @date
          AND IsAvailable = 0
          AND StartTime < @end
          AND EndTime > @start;

        INSERT INTO dbo.CounselorSchedule
            (EmployeeID, SchoolYear, ScheduleDay, StartTime, EndTime, IsAvailable)
        SELECT @id, SchoolYear, @date, StartTime, @start, 0
        FROM @RemovedDisabled
        WHERE StartTime < @start;

        INSERT INTO dbo.CounselorSchedule
            (EmployeeID, SchoolYear, ScheduleDay, StartTime, EndTime, IsAvailable)
        SELECT @id, SchoolYear, @date, @end, EndTime, 0
        FROM @RemovedDisabled
        WHERE EndTime > @end;

        INSERT INTO dbo.CounselorSchedule
            (EmployeeID, SchoolYear, ScheduleDay, StartTime, EndTime, IsAvailable)
        SELECT @id, @schoolYear, @date, @start, @end, 1
        WHERE NOT EXISTS (
            SELECT 1 FROM clauth.SchedulePublication p
            WHERE p.EmployeeId=@id AND p.EffectiveFrom<=@date AND p.EffectiveTo>@date
                AND p.WithdrawnByRevision IS NULL
        )
          AND NOT EXISTS (
            SELECT 1 FROM dbo.CounselorSchedule
            WHERE EmployeeID = @id
              AND ScheduleDay = @date
              AND IsAvailable = 1
              AND StartTime <= @start
              AND EndTime >= @end
        );
    END;
END;
GO

CREATE OR ALTER PROCEDURE clauth.EstablishClinicalResponsibility
    @CaseId int, @Owner varchar(7), @account uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    IF APPLOCK_MODE('public',CONCAT('CLFollowUpCase:',@CaseId),'Transaction') <> 'Exclusive'
        THROW 56481,'Required case lock unavailable.',1;
    IF NOT EXISTS(SELECT 1 FROM clauth.CaseResponsibility WITH(UPDLOCK,HOLDLOCK) WHERE CaseId=@CaseId)
        INSERT clauth.CaseResponsibility(CaseId,CurrentOwner,CurrentAccount,EstablishedUtc,ContinuityRestricted)
            VALUES(@CaseId,@Owner,@account,SYSUTCDATETIME(),0);
END;
GO

CREATE OR ALTER PROCEDURE clauth.CreateClinicalHandoff
    @HandoffId uniqueidentifier, @CaseId int, @issuer uniqueidentifier, @source uniqueidentifier, @recipient uniqueidentifier, @Destination varchar(7), @digest binary(32), @Reason varchar(32), @expires datetime2(3)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    IF APPLOCK_MODE('public',CONCAT('CLFollowUpCase:',@CaseId),'Transaction') <> 'Exclusive'
        THROW 56481,'Required case lock unavailable.',1;
    INSERT clauth.ClinicalHandoff(HandoffId,CaseId,AuthorAccount,SourceAccount,RecipientAccount,RecipientEmployee,CaseDigest,
        PurposeCode,ApprovedUtc,ExpiresUtc)
        VALUES(@HandoffId,@CaseId,@issuer,@source,@recipient,@Destination,@digest,@Reason,SYSUTCDATETIME(),@expires);
END;
GO

CREATE OR ALTER PROCEDURE clauth.AddClinicalHandoffItem
    @handoffId uniqueidentifier, @session int, @Type varchar(12), @Id int
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    DECLARE @CaseId int=(SELECT CaseId FROM clauth.ClinicalHandoff WHERE HandoffId=@handoffId);
    IF @CaseId IS NULL OR APPLOCK_MODE('public',CONCAT('CLFollowUpCase:',@CaseId),'Transaction') <> 'Exclusive'
        THROW 56481,'Required case lock unavailable.',1;
    IF NOT EXISTS (
        SELECT 1 FROM dbo.CounselingSession s JOIN dbo.StudentAssessment a ON a.SessionId=s.SessionId
        WHERE s.AppointmentId=@CaseId AND s.SessionId=@session
          AND (@Type='session' AND @Id=s.SessionId OR @Type='assessment' AND @Id=a.AssessmentId)
    ) THROW 56436,'Handoff item changed.',1;
    INSERT clauth.ClinicalHandoffItem(HandoffId,SessionId,ItemType,ItemId)
        VALUES(@handoffId,@session,@Type,@Id);
END;
GO

CREATE OR ALTER PROCEDURE clauth.AcceptClinicalHandoff
    @HandoffId uniqueidentifier, @CaseId int, @renewal bit
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    IF APPLOCK_MODE('public',CONCAT('CLFollowUpCase:',@CaseId),'Transaction') <> 'Exclusive'
        THROW 56481,'Required case lock unavailable.',1;
    DECLARE @now datetime2(3)=SYSUTCDATETIME();
    UPDATE clauth.ClinicalHandoff SET AcceptedUtc=@now,ActivatedUtc=CASE WHEN @renewal=1 THEN @now END
     WHERE HandoffId=@HandoffId AND CaseId=@CaseId AND AcceptedUtc IS NULL AND RevokedUtc IS NULL AND ExpiresUtc>@now;
    IF @@ROWCOUNT<>1 THROW 56436,'Handoff state changed.',1;
    IF @renewal=1 UPDATE clauth.CaseResponsibility SET ContinuityRestricted=0 WHERE CaseId=@CaseId;
END;
GO

CREATE OR ALTER PROCEDURE clauth.RevokeClinicalHandoff
    @HandoffId uniqueidentifier, @CaseId int
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    IF APPLOCK_MODE('public',CONCAT('CLFollowUpCase:',@CaseId),'Transaction') <> 'Exclusive'
        THROW 56481,'Required case lock unavailable.',1;
    DECLARE @ActivatedUtc datetime2(3)=(SELECT ActivatedUtc FROM clauth.ClinicalHandoff WITH(UPDLOCK,HOLDLOCK) WHERE HandoffId=@HandoffId AND CaseId=@CaseId);
    UPDATE clauth.ClinicalHandoff SET RevokedUtc=SYSUTCDATETIME() WHERE HandoffId=@HandoffId AND CaseId=@CaseId AND RevokedUtc IS NULL;
    IF @@ROWCOUNT<>1 THROW 56436,'Handoff state changed.',1;
    IF @ActivatedUtc IS NOT NULL UPDATE clauth.CaseResponsibility SET ContinuityRestricted=1 WHERE CaseId=@CaseId;
END;
GO

CREATE OR ALTER PROCEDURE clauth.TransferClinicalResponsibility
    @CaseId int, @AssessmentId int, @OwnerAccount uniqueidentifier, @HandoffId uniqueidentifier, @RecipientEmployee varchar(7), @RecipientAccount uniqueidentifier, @director uniqueidentifier, @requestId uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    IF APPLOCK_MODE('public',CONCAT('CLFollowUpCase:',@CaseId),'Transaction') <> 'Exclusive'
        THROW 56481,'Required case lock unavailable.',1;
    DECLARE @now datetime2(3)=SYSUTCDATETIME();
    UPDATE clauth.ClinicalHandoff SET ActivatedUtc=@now WHERE HandoffId=@HandoffId AND CaseId=@CaseId AND AcceptedUtc IS NOT NULL
        AND ActivatedUtc IS NULL AND RevokedUtc IS NULL AND ExpiresUtc>@now AND SourceAccount=@OwnerAccount
        AND RecipientAccount=@RecipientAccount AND RecipientEmployee=@RecipientEmployee;
    IF @@ROWCOUNT<>1 THROW 56436,'Handoff state changed.',1;
    UPDATE clauth.CaseResponsibility SET CurrentOwner=@RecipientEmployee,CurrentAccount=@RecipientAccount,ContinuityRestricted=0
        WHERE CaseId=@CaseId AND CurrentAccount=@OwnerAccount;
    IF @@ROWCOUNT<>1 THROW 56436,'Case owner changed.',1;
    INSERT clauth.ManagedFollowUpResponsibility(FollowUpId,CaseId,CurrentOwner)
    SELECT f.FollowUpID,@CaseId,@RecipientEmployee FROM dbo.SessionFollowUp f
      WHERE f.OriginalAppointmentId=@CaseId AND f.AssessmentId=@AssessmentId AND f.FollowUpStatus='Pending'
        AND f.ScheduledStartAt IS NULL AND f.ScheduledEndAt IS NULL AND f.FollowUpAppointmentID IS NULL
        AND NOT EXISTS(SELECT 1 FROM clauth.ManagedFollowUpResponsibility m WHERE m.FollowUpId=f.FollowUpId);
    UPDATE m SET CurrentOwner=@RecipientEmployee FROM clauth.ManagedFollowUpResponsibility m
      JOIN dbo.SessionFollowUp f ON f.FollowUpID=m.FollowUpId
      WHERE m.CaseId=@CaseId AND f.FollowUpStatus='Pending';
    INSERT clauth.CaseTransferEvent(CaseId,HandoffId,PriorAccount,RecipientAccount,DirectorAccount,RequestId,OccurredUtc)
        VALUES(@CaseId,@HandoffId,@OwnerAccount,@RecipientAccount,@director,@requestId,@now);
END;
GO

CREATE OR ALTER PROCEDURE clauth.SaveDirectorPreview
    @id uniqueidentifier, @Account uniqueidentifier, @Session uniqueidentifier, @RequestId uniqueidentifier, @Operation varchar(48), @target varchar(96), @digest binary(32), @payload nvarchar(2000)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') NOT IN ('Shared','Exclusive')
        THROW 56481,'Required scheduling or scope lock unavailable.',1;
    INSERT clauth.DirectorPreview(PreviewId,AccountId,SessionId,RequestId,Operation,Target,Digest,CommandJson,ExpiresUtc)
                    VALUES(@id,@Account,@Session,@RequestId,@Operation,@target,@digest,@payload,DATEADD(minute,5,SYSUTCDATETIME()));
END;
GO

CREATE OR ALTER PROCEDURE clauth.SaveClinicalDirectorReceipt
    @Account uniqueidentifier, @RequestId uniqueidentifier, @Digest binary(32), @result nvarchar(1000), @HandoffId uniqueidentifier, @Session uniqueidentifier, @Operation varchar(24)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    IF NOT EXISTS(SELECT 1 FROM clauth.DirectorPreview WHERE AccountId=@Account AND SessionId=@Session
        AND RequestId=@RequestId AND Operation=@Operation AND Digest=@Digest)
        THROW 56481,'Director preview binding unavailable.',1;
    INSERT clauth.DirectorCommandReceipt VALUES(@Account,@RequestId,@Digest,@result);
                        INSERT clauth.ClinicalHandoffEvent(HandoffId,AccountId,SessionId,RequestId,Operation,OccurredUtc)
                        VALUES(@HandoffId,@Account,@Session,@RequestId,@Operation,SYSUTCDATETIME());
END;
GO

CREATE OR ALTER PROCEDURE clauth.SaveDirectorReceipt
    @Account uniqueidentifier, @RequestId uniqueidentifier, @Digest binary(32), @result nvarchar(1000), @Session uniqueidentifier, @Operation varchar(48), @Department varchar(10), @schoolYear date, @Reason varchar(32), @Target varchar(96), @change nvarchar(1500)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    IF NOT EXISTS(SELECT 1 FROM clauth.DirectorPreview WHERE AccountId=@Account AND SessionId=@Session
        AND RequestId=@RequestId AND Operation=@Operation AND Target=@Target AND Digest=@Digest)
        THROW 56481,'Director preview binding unavailable.',1;
    INSERT clauth.DirectorCommandReceipt VALUES(@Account,@RequestId,@Digest,@result);
                    INSERT clauth.DirectorAuditEvent(OccurredUtc,AccountId,SessionId,RequestId,Operation,Department,SchoolYear,ReasonCode,Target,ChangeJson)
                    VALUES(SYSUTCDATETIME(),@Account,@Session,@RequestId,@Operation,@Department,@schoolYear,@Reason,@Target,@change);
END;
GO

CREATE OR ALTER PROCEDURE clauth.SetDirectorEligibility
    @Id bigint, @EmployeeId varchar(7), @from date, @state varchar(12)
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    UPDATE clauth.EligibilityPeriod SET EffectiveTo=@from WHERE Id=@Id;
                INSERT clauth.EligibilityPeriod(EmployeeId,EffectiveFrom,State,Provenance) OUTPUT inserted.Id
                    VALUES(@EmployeeId,@from,@state,'Strongly authenticated Director transition');
END;
GO

CREATE OR ALTER PROCEDURE clauth.EndDirectorResponsibility
    @Id bigint, @from date
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    UPDATE clauth.ResponsibilityPeriod SET EffectiveTo=@from WHERE Id=@Id;
END;
GO

CREATE OR ALTER PROCEDURE clauth.SetDirectorResponsibility
    @Id bigint, @employee varchar(7), @Department varchar(10), @Program varchar(10), @Grade int, @Start date, @from date, @until date
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    UPDATE clauth.ResponsibilityPeriod SET EffectiveTo=@from WHERE Id=@Id;
                INSERT clauth.ResponsibilityPeriod(EmployeeId,Department,Program,Grade,SchoolYear,EffectiveFrom,EffectiveTo,PredecessorId,Provenance)
                OUTPUT inserted.Id VALUES(@employee,@Department,@Program,@Grade,@Start,@from,@until,@Id,'Strongly authenticated Director transition');
END;
GO

CREATE OR ALTER PROCEDURE clauth.EndDirectorCoverage
    @Id bigint, @from date
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    UPDATE clauth.CoveragePeriod SET EffectiveTo=@from WHERE Id=@Id;
END;
GO

CREATE OR ALTER PROCEDURE clauth.SetDirectorCoverage
    @oldId bigint, @sourceId bigint, @substitute varchar(7), @from date, @until date
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT = 0 OR XACT_STATE() <> 1 OR APPLOCK_MODE('public','CounselLink.Director.EffectiveScope','Transaction') <> 'Exclusive'
        THROW 56481,'Required scope lock unavailable.',1;
    UPDATE clauth.CoveragePeriod SET EffectiveTo=@from WHERE Id=@oldId;
                INSERT clauth.CoveragePeriod(ResponsibilityId,SubstituteId,EffectiveFrom,EffectiveTo) OUTPUT inserted.Id
                VALUES(@sourceId,@substitute,@from,@until);
END;
GO

CREATE OR ALTER PROCEDURE clauth.AppendCounselingRequestAudit
    @Correlation uniqueidentifier, @Account uniqueidentifier, @Session uniqueidentifier, @Operation varchar(96), @Decision varchar(24)
AS
BEGIN
    SET NOCOUNT ON;
    INSERT clauth.SecurityAudit(OccurredUtc,CorrelationID,AccountID,SessionID,Operation,Decision)
    VALUES(SYSUTCDATETIME(),@Correlation,@Account,@Session,@Operation,@Decision);
END;
GO
