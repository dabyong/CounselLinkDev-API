SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @lock<0 THROW 56438,'Effective scope unavailable.',1;
IF EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='006-clinical-case-responsibility')
BEGIN
    IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='006-clinical-case-responsibility' AND ScriptSha256=__HASH__)
        THROW 56438,'Clinical case responsibility receipt differs.',1;
    COMMIT;
    RETURN;
END;

CREATE TABLE clauth.CaseResponsibility (
    CaseId int NOT NULL CONSTRAINT PK_CLCaseResponsibility PRIMARY KEY,
    CurrentOwner varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    CurrentAccount uniqueidentifier NOT NULL,
    EstablishedUtc datetime2(3) NOT NULL,
    ContinuityRestricted bit NOT NULL,
    Version rowversion NOT NULL,
    CONSTRAINT FK_CLCaseResponsibility_Evidence FOREIGN KEY(CaseId) REFERENCES clauth.AppointmentScopeEvidence(AppointmentId),
    CONSTRAINT FK_CLCaseResponsibility_Owner FOREIGN KEY(CurrentOwner) REFERENCES dbo.Counselor(EmployeeID)
);

CREATE TABLE clauth.ManagedFollowUpResponsibility (
    FollowUpId int NOT NULL CONSTRAINT PK_CLManagedFollowUpResponsibility PRIMARY KEY,
    CaseId int NOT NULL,
    CurrentOwner varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    Version rowversion NOT NULL,
    CONSTRAINT FK_CLManagedFollowUpResponsibility_FollowUp FOREIGN KEY(FollowUpId) REFERENCES dbo.SessionFollowUp(FollowUpID),
    CONSTRAINT FK_CLManagedFollowUpResponsibility_Case FOREIGN KEY(CaseId) REFERENCES clauth.CaseResponsibility(CaseId),
    CONSTRAINT FK_CLManagedFollowUpResponsibility_Owner FOREIGN KEY(CurrentOwner) REFERENCES dbo.Counselor(EmployeeID)
);
CREATE INDEX IX_CLManagedFollowUpResponsibility_Case ON clauth.ManagedFollowUpResponsibility(CaseId,FollowUpId);

CREATE TABLE clauth.ClinicalHandoff (
    HandoffId uniqueidentifier NOT NULL CONSTRAINT PK_CLClinicalHandoff PRIMARY KEY,
    CaseId int NOT NULL,
    AuthorAccount uniqueidentifier NOT NULL,
    SourceAccount uniqueidentifier NOT NULL,
    RecipientAccount uniqueidentifier NOT NULL,
    RecipientEmployee varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
    CaseDigest binary(32) NOT NULL,
    PurposeCode varchar(32) NOT NULL,
    ApprovedUtc datetime2(3) NOT NULL,
    ExpiresUtc datetime2(3) NOT NULL,
    AcceptedUtc datetime2(3) NULL,
    ActivatedUtc datetime2(3) NULL,
    RevokedUtc datetime2(3) NULL,
    Version rowversion NOT NULL,
    CONSTRAINT FK_CLClinicalHandoff_Case FOREIGN KEY(CaseId) REFERENCES clauth.CaseResponsibility(CaseId),
    CONSTRAINT FK_CLClinicalHandoff_Recipient FOREIGN KEY(RecipientEmployee) REFERENCES dbo.Counselor(EmployeeID),
    CONSTRAINT CK_CLClinicalHandoff_Timing CHECK(ExpiresUtc>ApprovedUtc
        AND (AcceptedUtc IS NULL OR AcceptedUtc>=ApprovedUtc AND AcceptedUtc<ExpiresUtc)
        AND (ActivatedUtc IS NULL OR AcceptedUtc IS NOT NULL AND ActivatedUtc>=AcceptedUtc AND ActivatedUtc<ExpiresUtc)
        AND (RevokedUtc IS NULL OR RevokedUtc>=ApprovedUtc)),
    CONSTRAINT UQ_CLClinicalHandoff_CaseId UNIQUE(CaseId,HandoffId)
);
CREATE INDEX IX_CLClinicalHandoff_Recipient ON clauth.ClinicalHandoff(CaseId,RecipientAccount,ExpiresUtc) INCLUDE(ActivatedUtc,RevokedUtc);

CREATE TABLE clauth.ClinicalHandoffItem (
    HandoffId uniqueidentifier NOT NULL,
    SessionId int NOT NULL,
    ItemType varchar(12) NOT NULL,
    ItemId int NOT NULL,
    CONSTRAINT PK_CLClinicalHandoffItem PRIMARY KEY(HandoffId,ItemType,ItemId),
    CONSTRAINT FK_CLClinicalHandoffItem_Handoff FOREIGN KEY(HandoffId) REFERENCES clauth.ClinicalHandoff(HandoffId),
    CONSTRAINT FK_CLClinicalHandoffItem_Session FOREIGN KEY(SessionId) REFERENCES dbo.CounselingSession(SessionID),
    CONSTRAINT CK_CLClinicalHandoffItem_Type CHECK(ItemId>0 AND (ItemType='assessment' OR ItemType='session' AND ItemId=SessionId))
);

CREATE TABLE clauth.ClinicalHandoffEvent (
    Id bigint IDENTITY CONSTRAINT PK_CLClinicalHandoffEvent PRIMARY KEY,
    HandoffId uniqueidentifier NOT NULL,
    AccountId uniqueidentifier NOT NULL,
    SessionId uniqueidentifier NOT NULL,
    RequestId uniqueidentifier NOT NULL,
    Operation varchar(24) NOT NULL,
    OccurredUtc datetime2(3) NOT NULL,
    CONSTRAINT FK_CLClinicalHandoffEvent_Handoff FOREIGN KEY(HandoffId) REFERENCES clauth.ClinicalHandoff(HandoffId),
    CONSTRAINT UQ_CLClinicalHandoffEvent_Request UNIQUE(AccountId,RequestId)
);

CREATE TABLE clauth.CaseTransferEvent (
    Id bigint IDENTITY CONSTRAINT PK_CLCaseTransferEvent PRIMARY KEY,
    CaseId int NOT NULL,
    HandoffId uniqueidentifier NOT NULL,
    PriorAccount uniqueidentifier NOT NULL,
    RecipientAccount uniqueidentifier NOT NULL,
    DirectorAccount uniqueidentifier NOT NULL,
    RequestId uniqueidentifier NOT NULL,
    OccurredUtc datetime2(3) NOT NULL,
    CONSTRAINT FK_CLCaseTransferEvent_Handoff FOREIGN KEY(CaseId,HandoffId) REFERENCES clauth.ClinicalHandoff(CaseId,HandoffId),
    CONSTRAINT UQ_CLCaseTransferEvent_Request UNIQUE(DirectorAccount,RequestId),
    CONSTRAINT UQ_CLCaseTransferEvent_Handoff UNIQUE(HandoffId),
    CONSTRAINT CK_CLCaseTransferEvent_Accounts CHECK(PriorAccount<>RecipientAccount)
);

__COMPATIBILITY__
INSERT clauth.SchemaMigration VALUES('006-clinical-case-responsibility',__HASH__,SYSUTCDATETIME());
COMMIT;
