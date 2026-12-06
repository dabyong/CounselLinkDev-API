:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
SET NOCOUNT ON;
:r .\VerifyState.sql
SELECT VersionKey,CONVERT(varchar(64),ScriptSha256,2) PackageSHA256 FROM clauth.SchemaMigration
WHERE VersionKey IN ('008-r1a-clinical-completion-integrity','009-r1b-historical-department-ownership',
 '010-r4b-confirmed-transfer-authority','011-r4b-confirmed-transfer-workflow') ORDER BY VersionKey;
