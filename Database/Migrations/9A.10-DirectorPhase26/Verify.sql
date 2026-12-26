:ON ERROR EXIT
:r .\Variables.sql
:r .\Preflight.sql
:r .\VerifyState.sql
SELECT VersionKey,CONVERT(varchar(64),ScriptSha256,2) SHA256 FROM clauth.SchemaMigration
 WHERE VersionKey LIKE '01[2-5]-%' ORDER BY VersionKey;
GO
