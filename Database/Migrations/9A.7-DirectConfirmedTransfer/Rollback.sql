:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF @@TRANCOUNT<>0 THROW 56539,'Direct transfer rollback must own its transaction.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',@LockMode='Exclusive',
    @LockOwner='Transaction',@DbPrincipal='public',@LockTimeout=8000;
IF @lock<0 THROW 56539,'Direct transfer rollback scope lock unavailable.',1;
:r .\VerifyState.sql
IF EXISTS(SELECT 1 FROM clauth.DirectConfirmedTransfer WITH(UPDLOCK,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM clauth.DirectConfirmedTransferNotice WITH(UPDLOCK,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM clauth.DirectorPreview WITH(UPDLOCK,HOLDLOCK) WHERE Operation='execute_confirmed_transfer')
 OR EXISTS(SELECT 1 FROM clauth.DirectorAuditEvent WITH(UPDLOCK,HOLDLOCK) WHERE Operation='execute_confirmed_transfer')
 THROW 56538,'Direct transfer rollback refused to preserve command and audit evidence.',1;
:r .\PreserveLegacyBefore.sql
DROP PROCEDURE clauth.ReadDirectConfirmedTransferNotices,clauth.ReadDirectConfirmedTransfers,clauth.ExecuteDirectConfirmedTransfer;
DROP PROCEDURE clauth.CheckDirectConfirmedTransferAuthority;
DROP USER CL_REV11_DirectAuthoritySigner;
DROP CERTIFICATE CL_REV11_DirectAuthorityCert;
DROP TABLE clauth.DirectConfirmedTransferNotice,clauth.DirectConfirmedTransfer;
GO
:r .\RestoreConsentSchedule.sql
GO
GRANT EXECUTE ON clauth.CreateConfirmedTransfer TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.DecideConfirmedTransfer TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadConfirmedTransfers TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadConfirmedTransferNotices TO cl9a_counseling_runtime;
GRANT EXECUTE ON clauth.ReadConfirmedTransferReconcile TO cl9a_counseling_runtime;
DELETE clauth.SchemaMigration WHERE VersionKey='012-rev11-direct-confirmed-transfer';
:r .\Predecessor.sql
:r .\PreserveLegacyAfter.sql
COMMIT TRANSACTION;
