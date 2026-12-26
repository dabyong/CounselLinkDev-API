:ON ERROR EXIT
SET NOCOUNT ON;
:r .\Target.sql

DECLARE @version varchar(80)='008-r1a-clinical-completion-integrity',
        @objectId int=OBJECT_ID(N'clauth.CompleteClinicalAppointmentForEffectiveScope',N'P'),
        @old binary(32)=0xC18AE9375D1251EA5530D995A6C76A01C48BB90D5B77575AE07B7523D142C170,
        @new binary(32)=0x6C64297522F41F564CABEDAD37A0B1AC781E77F2671B4E13FCA0AF95E438D30D;
DECLARE @definition nvarchar(max)=REPLACE(OBJECT_DEFINITION(@objectId),CHAR(13),'');
IF LEFT(@definition,16)=N'ALTER PROCEDURE ' SET @definition=STUFF(@definition,1,5,N'CREATE');
DECLARE @current binary(32)=HASHBYTES('SHA2_256',@definition);
IF @current IS NULL OR @current NOT IN (@old,@new) OR NOT EXISTS (
    SELECT 1 FROM sys.sql_modules WHERE object_id=@objectId AND uses_ansi_nulls=1 AND uses_quoted_identifier=1)
    THROW 56201,'Unexpected effective-scope completion definition or module settings.',1;


IF EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey=@version AND ScriptSha256<>@new)
 OR (@current=@new AND NOT EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey=@version))
 OR (@current=@old AND EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey=@version))
    THROW 56202,'R1A migration receipt and definition disagree.',1;

DECLARE @expected varchar(12)='$(ExpectedState)';
IF @expected NOT IN ('Applied','Baseline')
 OR (@expected='Applied' AND @current<>@new) OR (@expected='Baseline' AND @current<>@old)
    THROW 56204,'R1A verification state differs from the requested state.',1;
SELECT @expected AS VerifiedState, @objectId AS ProcedureObjectId,
       CONVERT(varchar(64),@current,2) AS CanonicalDefinitionSha256,
       CONVERT(varchar(64),HASHBYTES('SHA2_256',
           REPLACE(OBJECT_DEFINITION(@objectId),CHAR(13),'')),2) AS CatalogDefinitionSha256;
