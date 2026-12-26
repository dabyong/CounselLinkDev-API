:r .\Predecessor.sql
IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>15
 OR EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey LIKE '016-%')
 OR OBJECT_ID('clauth.CheckDirectorDashboardService') IS NOT NULL
 OR USER_ID('CL_DirectorDashboardServiceSigner') IS NOT NULL
 OR CERT_ID('CL_DirectorDashboardServiceCert') IS NOT NULL
 THROW 56600,'Director dashboard authorization migration is already present or differs.',1;
