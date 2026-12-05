:ON ERROR EXIT
SET NOCOUNT ON;
:r .\Target.sql
:r .\Expected.sql
DECLARE @state varchar(12)='$(ExpectedState)';
:r .\VerifyState.sql
SELECT @state AS VerifiedState,@r1bVersion AS Receipt,CONVERT(varchar(64),@r1bReceipt,2) AS PackageSha256;
SELECT ModuleName,CONVERT(varchar(64),DefinitionSha256,2) AS CanonicalDefinitionSha256 FROM @actual ORDER BY ModuleName;
