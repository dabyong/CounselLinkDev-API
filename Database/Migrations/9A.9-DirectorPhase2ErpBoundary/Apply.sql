:ON ERROR EXIT
:r .\Variables.sql
:r ..\9A.8-DirectorPhase2\Preflight.sql
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @LockResult int;
EXEC @LockResult=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @LockResult<0 THROW 56600,'Director Phase 2 catalog is busy.',1;
IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>13
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='013-director-phase2'
    AND ScriptSha256=0x89F6B7C048B637860060D21ABF7C65FAEDFB08D60877E6C45296021FBF9B91D0)
 OR CERT_ID('CL_DirectorPhase2ErpCert') IS NOT NULL
 THROW 56600,'Director ERP boundary predecessor differs.',1;
:r .\Sign.sql
INSERT clauth.SchemaMigration(VersionKey,ScriptSha256,AppliedUtc)
 VALUES('014-director-phase2-erp-boundary',$(PackageHash),SYSUTCDATETIME());
:r .\VerifyState.sql
COMMIT TRANSACTION;
GO
