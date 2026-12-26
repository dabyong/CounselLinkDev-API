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
IF @result<0 THROW 56539,'Workflow migration scope lock unavailable.',1;
IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>10 OR EXISTS(SELECT 1 FROM clauth.ConfirmedTransferProposal)
 OR OBJECT_ID('clauth.ConfirmedTransferEvent') IS NOT NULL
 OR HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('clauth.ScheduleReservations')),CHAR(13),''))<>0x9F72B18BA73E389BE481502657627D44A5EDEB0B80F16E50CCE87C61085EF7DF
 OR HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_ValidateBooking')),CHAR(13),''))<>0x42F6B42C7FB355CA0374ED09CDCBC6854D77B2971946BC417C74992EC5E536A4
 OR HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('clauth.ChangeSchedule')),CHAR(13),''))<>0x7BC3A6DC91B0E243BF4BA21D7745069EFF8B56DFCDA556E9E76F5961037BEF9E
 THROW 56539,'Workflow migration scheduling or ledger baseline differs.',1;
GO
:r .\Schema.sql
GO
:r .\Schedule.sql
GO
:r .\Commands.sql
GO
:r .\Reads.sql
GO
GRANT EXECUTE ON clauth.CreateConfirmedTransfer TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.DecideConfirmedTransfer TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadConfirmedTransfers TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadConfirmedTransferNotices TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadConfirmedTransferReconcile TO cl9a_counseling_runtime;
INSERT clauth.SchemaMigration(VersionKey,ScriptSha256,AppliedUtc)
VALUES('011-r4b-confirmed-transfer-workflow',$(PackageHash),SYSUTCDATETIME());
COMMIT TRANSACTION;
