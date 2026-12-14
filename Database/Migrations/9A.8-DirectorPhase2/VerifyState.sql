IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='013-director-phase2' AND ScriptSha256=$(PackageHash))
 OR OBJECT_ID('clauth.DirectorResponsibilityName','U') IS NULL
 OR OBJECT_ID('clauth.SearchDirectorEmployees','P') IS NULL
 OR OBJECT_ID('clauth.SetDirectorPersonnel','P') IS NULL
 OR OBJECT_ID('clauth.ReadDirectorDashboardReport','P') IS NULL
 OR OBJECT_ID('clauth.ReadDirectorReportOptions','P') IS NULL
 OR OBJECT_ID('clauth.ReadDirectorActiveCases','P') IS NULL
 OR (SELECT COUNT(*) FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('cl9a_counseling_runtime')
       AND major_id IN(OBJECT_ID('clauth.SearchDirectorEmployees'),OBJECT_ID('clauth.SetDirectorPersonnel'),
                       OBJECT_ID('clauth.ReadDirectorDashboardReport'),OBJECT_ID('clauth.ReadDirectorReportOptions'),
                       OBJECT_ID('clauth.ReadDirectorActiveCases'))
       AND state='G' AND class=1 AND minor_id=0 AND permission_name='EXECUTE')<>5
 OR EXISTS(SELECT 1 FROM sys.database_permissions WHERE grantee_principal_id IN(0,USER_ID('cl9a_erp_runtime'))
       AND major_id IN(OBJECT_ID('clauth.SearchDirectorEmployees'),OBJECT_ID('clauth.SetDirectorPersonnel'),
                       OBJECT_ID('clauth.ReadDirectorDashboardReport'),OBJECT_ID('clauth.ReadDirectorReportOptions'),
                       OBJECT_ID('clauth.ReadDirectorActiveCases'),
                       OBJECT_ID('clauth.DirectorResponsibilityName')))
 THROW 56600,'Director Phase 2 state or grants differ.',1;
