:ON ERROR EXIT
:r .\Predecessor.sql
-- Apply is transactional. A committed receipt must remain immutable.
IF EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey LIKE '016-%')
 THROW 56600,'Committed receipt 016 is immutable. Revert the application first, then use the verified pre-016 backup only if its data-loss boundary is approved.',1;
IF OBJECT_ID('clauth.CheckDirectorDashboardService') IS NOT NULL
 OR USER_ID('CL_DirectorDashboardServiceSigner') IS NOT NULL
 OR CERT_ID('CL_DirectorDashboardServiceCert') IS NOT NULL
 THROW 56600,'Unexpected partial artifacts require review; no objects were removed.',1;
SELECT 'No committed migration or partial objects to roll back.' AS Result;
