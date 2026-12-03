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
IF @lock<0 THROW 56430,'Operational scope lock unavailable.',1;
IF EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='005-operational-appointments')
BEGIN
 IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='005-operational-appointments' AND ScriptSha256=__HASH__)
  THROW 56430,'Operational appointment receipt differs.',1;
 COMMIT;
 RETURN;
END;
CREATE TABLE clauth.AppointmentScopeEvidence (
 AppointmentId int NOT NULL CONSTRAINT PK_CLAppointmentScopeEvidence PRIMARY KEY,
 StudentId varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
 StudentAccount uniqueidentifier NOT NULL,
 EnrollmentId int NOT NULL,
 SchoolYear date NOT NULL,
 Department varchar(10) NOT NULL,
 Program varchar(10) NOT NULL,
 Grade int NOT NULL,
 OriginalEmployeeId varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
 OriginalDate date NOT NULL,
 OriginalStart time(0) NOT NULL,
 OriginalEnd time(0) NOT NULL,
 IntakeRequestId uniqueidentifier NULL,
 Source varchar(24) NOT NULL,
 RecordedUtc datetime2(3) NOT NULL,
 CONSTRAINT FK_CLAppointmentScopeEvidence_Appointment FOREIGN KEY(AppointmentId) REFERENCES dbo.Appointment(AppointmentID),
 CONSTRAINT FK_CLAppointmentScopeEvidence_Original FOREIGN KEY(OriginalEmployeeId) REFERENCES dbo.Counselor(EmployeeID),
 CONSTRAINT CK_CLAppointmentScopeEvidence_Source CHECK(
   Source='student_intake' AND IntakeRequestId IS NOT NULL AND OriginalEmployeeId IS NULL
   OR Source IN('student_booking','student_draft_submit') AND IntakeRequestId IS NULL AND OriginalEmployeeId IS NOT NULL),
 CONSTRAINT CK_CLAppointmentScopeEvidence_Slot CHECK(OriginalStart<OriginalEnd AND Grade BETWEEN 1 AND 12)
);
CREATE UNIQUE INDEX UX_CLAppointmentScopeEvidence_Intake ON clauth.AppointmentScopeEvidence(StudentAccount,IntakeRequestId)
 WHERE IntakeRequestId IS NOT NULL;
CREATE INDEX IX_CLAppointmentScopeEvidence_Scope ON clauth.AppointmentScopeEvidence(SchoolYear,Department,AppointmentId);
CREATE TABLE clauth.AppointmentOwnerEvent (
 Id bigint IDENTITY CONSTRAINT PK_CLAppointmentOwnerEvent PRIMARY KEY,
 AppointmentId int NOT NULL,
 AccountId uniqueidentifier NOT NULL,
 RequestId uniqueidentifier NOT NULL,
 PreviousOwner varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NULL,
 NewOwner varchar(7) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
 OccurredUtc datetime2(3) NOT NULL,
 CONSTRAINT FK_CLAppointmentOwnerEvent_Evidence FOREIGN KEY(AppointmentId) REFERENCES clauth.AppointmentScopeEvidence(AppointmentId),
 CONSTRAINT FK_CLAppointmentOwnerEvent_Previous FOREIGN KEY(PreviousOwner) REFERENCES dbo.Counselor(EmployeeID),
 CONSTRAINT FK_CLAppointmentOwnerEvent_New FOREIGN KEY(NewOwner) REFERENCES dbo.Counselor(EmployeeID),
 CONSTRAINT UQ_CLAppointmentOwnerEvent_Command UNIQUE(AccountId,RequestId),
 CONSTRAINT CK_CLAppointmentOwnerEvent_Change CHECK(PreviousOwner IS NULL OR PreviousOwner<>NewOwner)
);
CREATE INDEX IX_CLAppointmentOwnerEvent_Appointment ON clauth.AppointmentOwnerEvent(AppointmentId,Id);
INSERT clauth.SchemaMigration VALUES('005-operational-appointments',__HASH__,SYSUTCDATETIME());
COMMIT;
