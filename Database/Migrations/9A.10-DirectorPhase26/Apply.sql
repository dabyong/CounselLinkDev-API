:ON ERROR EXIT
:r .\Variables.sql
:r .\Preflight.sql
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @LockResult int;
EXEC @LockResult=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @LockResult<0 THROW 56600,'Director Phase 2.6 catalog is busy.',1;
:r .\VerifyPredecessor.sql
GO
:r .\Reporting.sql
:r .\ActiveCases.sql
:r .\Sign.sql
INSERT clauth.SchemaMigration(VersionKey,ScriptSha256,AppliedUtc)
 VALUES('015-director-phase26-reads',$(PackageHash),SYSUTCDATETIME());
:r .\VerifyState.sql
COMMIT TRANSACTION;
GO
