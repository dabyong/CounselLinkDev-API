param([Parameter(Mandatory)][ValidateSet("Login")][string]$Kind)
$ErrorActionPreference='Stop'
$cn=[Data.SqlClient.SqlConnection]::new("Server=lpc:$env:COMPUTERNAME\SQLEXPRESS;Database=CounselLink_LegacyERP_Recovery;Integrated Security=true;Pooling=false")
$cn.Open()
try{
$q=$cn.CreateCommand()
$q.CommandTimeout=120
$q.CommandText="SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(500))"
$folder=$q.ExecuteScalar()
if((Get-Acl $folder).Access.IdentityReference.Value -match 'Everyone|Authenticated Users|BUILTIN\\Users'){throw 'backup ACL'}
$id=[guid]::NewGuid().ToString('N')
$file=Join-Path $folder "SA04C-$id.bak"
if(Test-Path $file){throw 'collision'}
$q.CommandText=@"
IF DB_NAME()<>'CounselLink_LegacyERP_Recovery' OR DB_ID()<>77 OR CONNECTIONPROPERTY('net_transport')<>'Shared memory'
  OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.SmartAspManifestDisposable'
     AND CONVERT(nvarchar(64),value)=N'LEGACY-ERP-RECOVERY-20261218')
  OR (SELECT COUNT(*) FROM clauth.SchemaMigration)<>9
  OR NOT EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='008-r1a-clinical-completion-integrity'
     AND ScriptSha256=0x6C64297522F41F564CABEDAD37A0B1AC781E77F2671B4E13FCA0AF95E438D30D)
  OR NOT EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='013-smartasp-legacy-completion-guard'
     AND ScriptSha256=0x3A822289116BC61202ED079E8EFA88AC9B167768B084D972C5BC18F97A59C94A)
  OR NOT EXISTS (SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150
     AND is_trustworthy_on=0 AND is_db_chaining_on=0)
 THROW 56620,'Legacy disposable target refused.',1;
DECLARE @digest binary(32),@rows bigint;
EXEC ops.GetFixtureDigest @digest OUTPUT,@rows OUTPUT;
IF @rows<>647 OR @digest IS NULL OR @digest<>0x95EB2B2A261CCD9A2CD50884929DD532AA2FB6EC9E42A26040801EA3D70CE927
 THROW 56620,'Legacy fixture digest refused.',1;
IF DB_ID('CounselLink_SA04C_Login') IS NOT NULL THROW 56620,'Target exists',1;
BACKUP DATABASE [CounselLink_LegacyERP_Recovery] TO DISK=@file WITH COPY_ONLY,CHECKSUM;
RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM;
DECLARE @data nvarchar(4000)=CONCAT(CONVERT(nvarchar(1000),SERVERPROPERTY('InstanceDefaultDataPath')),N'SA04C_$id.mdf'),
@log nvarchar(4000)=CONCAT(CONVERT(nvarchar(1000),SERVERPROPERTY('InstanceDefaultLogPath')),N'SA04C_$id.ldf');
RESTORE DATABASE [CounselLink_SA04C_$Kind] FROM DISK=@file WITH CHECKSUM,RECOVERY,
MOVE 'CounselLink_Phase91B_Staging' TO @data,MOVE 'CounselLink_Phase91B_Staging_log' TO @log;
EXEC [CounselLink_SA04C_$Kind].sys.sp_addextendedproperty @name='CounselLink.SA04CDisposable',@value='SA04C-$Kind-ISOLATED';
SELECT DB_ID('CounselLink_SA04C_$Kind');
"@
[void]$q.Parameters.AddWithValue('@file',$file)
$q.ExecuteScalar()
}finally{$cn.Dispose()}
