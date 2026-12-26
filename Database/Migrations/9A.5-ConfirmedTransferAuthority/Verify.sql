:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
SET NOCOUNT ON;
:r .\VerifyObjects.sql
IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>10 OR NOT EXISTS (SELECT 1 FROM clauth.SchemaMigration
 WHERE VersionKey='010-r4b-confirmed-transfer-authority' AND ScriptSha256=$(PackageHash))
 THROW 56537,'Transfer authority receipt differs.',1;
SELECT VersionKey,CONVERT(varchar(64),ScriptSha256,2) PackageSHA256 FROM clauth.SchemaMigration
 WHERE VersionKey='010-r4b-confirmed-transfer-authority';
SELECT OBJECT_SCHEMA_NAME(major_id) AS SchemaName,OBJECT_NAME(major_id) AS ObjectName,
 COL_NAME(major_id,minor_id) AS ColumnName,permission_name AS PermissionName
 FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('CL_R4B_AuthoritySigner')
 ORDER BY SchemaName,ObjectName,ColumnName;
