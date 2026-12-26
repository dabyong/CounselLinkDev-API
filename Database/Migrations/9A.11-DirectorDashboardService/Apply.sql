:ON ERROR EXIT
:r .\Variables.sql
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @LockResult int;
EXEC @LockResult=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @LockResult<0 THROW 56600,'Director scope catalog is busy.',1;
:r .\Preflight.sql
GO
:r .\Eligibility.sql
:r .\Sign.sql
INSERT clauth.SchemaMigration(VersionKey,ScriptSha256,AppliedUtc)
 VALUES('016-director-dashboard-service-boundary',$(PackageHash),SYSUTCDATETIME());
:r .\VerifyState.sql
COMMIT TRANSACTION;
GO
