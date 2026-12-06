:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
SET NOCOUNT ON;
:r .\VerifyState.sql
SELECT VersionKey,CONVERT(varchar(64),ScriptSha256,2) PackageSHA256 FROM clauth.SchemaMigration ORDER BY VersionKey;
SELECT COUNT_BIG(*) DirectTransfers FROM clauth.DirectConfirmedTransfer;
SELECT COUNT_BIG(*) DirectNotices FROM clauth.DirectConfirmedTransferNotice;
