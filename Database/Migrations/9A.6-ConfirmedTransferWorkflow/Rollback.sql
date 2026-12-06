:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
DECLARE @result int;
EXEC @result=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',@LockMode='Exclusive',
 @LockOwner='Transaction',@DbPrincipal='public',@LockTimeout=8000;
IF @result<0 THROW 56539,'Workflow rollback scope lock unavailable.',1;
:r .\VerifyState.sql
IF EXISTS(SELECT 1 FROM clauth.ConfirmedTransferProposal WITH(UPDLOCK,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM clauth.ConfirmedTransferEvent WITH(UPDLOCK,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM clauth.ConfirmedTransferNotice WITH(UPDLOCK,HOLDLOCK))
 THROW 56538,'Workflow rollback refused to preserve transfer and consent evidence.',1;
DROP PROCEDURE clauth.ReadConfirmedTransferReconcile,clauth.ReadConfirmedTransferNotices,clauth.ReadConfirmedTransfers,
 clauth.DecideConfirmedTransfer,clauth.CreateConfirmedTransfer,clauth.LockConfirmedTransfer,clauth.AppendConfirmedTransferEvent;
DROP FUNCTION clauth.ConfirmedTransferHasConflict;
DROP PROCEDURE clauth.ChangeSchedule,dbo.spCL_ValidateBooking;
DROP FUNCTION clauth.ScheduleReservations;
DROP TABLE clauth.ConfirmedTransferNotice,clauth.ConfirmedTransferEvent;
ALTER TABLE clauth.ConfirmedTransferProposal DROP CONSTRAINT DF_CLConfirmedTransfer_Reason;
ALTER TABLE clauth.ConfirmedTransferProposal DROP COLUMN ReasonCode,Revision;
GO
:r .\RestoreSchedule.sql
GO
GRANT SELECT ON clauth.ScheduleReservations TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ChangeSchedule TO cl9a_counseling_runtime;
GRANT EXECUTE ON dbo.spCL_ValidateBooking TO cl9a_counseling_runtime;
IF ISNULL(HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('clauth.ScheduleReservations')),CHAR(13),'')),0x)<>0x9F72B18BA73E389BE481502657627D44A5EDEB0B80F16E50CCE87C61085EF7DF
 OR ISNULL(HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_ValidateBooking')),CHAR(13),'')),0x)<>0x42F6B42C7FB355CA0374ED09CDCBC6854D77B2971946BC417C74992EC5E536A4
 OR ISNULL(HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('clauth.ChangeSchedule')),CHAR(13),'')),0x)<>0x7BC3A6DC91B0E243BF4BA21D7745069EFF8B56DFCDA556E9E76F5961037BEF9E
 THROW 56539,'Baseline scheduling restore differs.',1;
DELETE clauth.SchemaMigration WHERE VersionKey='011-r4b-confirmed-transfer-workflow';
COMMIT TRANSACTION;
