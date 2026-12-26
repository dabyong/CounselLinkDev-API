:ON ERROR EXIT
:r .\Variables.sql
:r .\Preflight.sql
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
DECLARE @LockResult int;
EXEC @LockResult=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @LockResult<0 THROW 56600,'Director Phase 2 catalog is busy.',1;
IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>12
 OR OBJECT_ID('clauth.SearchDirectorEmployees') IS NOT NULL
 OR OBJECT_ID('clauth.SetDirectorPersonnel') IS NOT NULL
 OR OBJECT_ID('clauth.DirectorResponsibilityName') IS NOT NULL
 OR OBJECT_ID('clauth.ReadDirectorDashboardReport') IS NOT NULL
 OR OBJECT_ID('clauth.ReadDirectorReportOptions') IS NOT NULL
 OR OBJECT_ID('clauth.ReadDirectorActiveCases') IS NOT NULL
 THROW 56600,'Unexpected Director Phase 2 predecessor objects.',1;
GO
:r .\Personnel.sql
:r .\Reporting.sql
:r .\ActiveCases.sql
GRANT EXECUTE ON OBJECT::clauth.SearchDirectorEmployees TO cl9a_counseling_runtime;
GRANT EXECUTE ON OBJECT::clauth.SetDirectorPersonnel TO cl9a_counseling_runtime;
GRANT EXECUTE ON OBJECT::clauth.ReadDirectorDashboardReport TO cl9a_counseling_runtime;
GRANT EXECUTE ON OBJECT::clauth.ReadDirectorReportOptions TO cl9a_counseling_runtime;
GRANT EXECUTE ON OBJECT::clauth.ReadDirectorActiveCases TO cl9a_counseling_runtime;
INSERT clauth.SchemaMigration(VersionKey,ScriptSha256,AppliedUtc)
 VALUES('013-director-phase2',$(PackageHash),SYSUTCDATETIME());
:r .\VerifyState.sql
COMMIT TRANSACTION;
GO
