:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
IF @@TRANCOUNT<>0 THROW 56536,'Transfer authority rollback must own its transaction.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',@LockMode='Exclusive',
    @LockOwner='Transaction',@LockTimeout=8000,@DbPrincipal='public';
IF @lock<0 THROW 56536,'Effective scope lock unavailable for transfer authority rollback.',1;
:r .\VerifyObjects.sql
IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>10 OR NOT EXISTS (SELECT 1 FROM clauth.SchemaMigration
 WHERE VersionKey='010-r4b-confirmed-transfer-authority' AND ScriptSha256=$(PackageHash))
 THROW 56537,'Transfer authority receipt differs.',1;
IF EXISTS (SELECT 1 FROM clauth.ConfirmedTransferProposal WITH(UPDLOCK,HOLDLOCK))
 THROW 56538,'Preserve transfer proposal evidence. Empty-only rollback refused.',1;
DROP PROCEDURE clauth.CheckConfirmedTransferAuthority;
DROP USER CL_R4B_AuthoritySigner;
DROP CERTIFICATE CL_R4B_AuthorityCert;
DROP TABLE clauth.ConfirmedTransferProposal;
DELETE clauth.SchemaMigration WHERE VersionKey='010-r4b-confirmed-transfer-authority';
COMMIT TRANSACTION;
