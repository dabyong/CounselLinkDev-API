param([Parameter(Mandatory)][ValidateSet("Mutation","Concurrency","Acceptance")][string]$Kind)
$ErrorActionPreference='Stop'
$cn=[Data.SqlClient.SqlConnection]::new("Server=lpc:$env:COMPUTERNAME\SQLEXPRESS;Database=CounselLink_DirectorPhase29G;Integrated Security=true;Pooling=false")
$cn.Open()
try{
$q=$cn.CreateCommand()
$q.CommandTimeout=120
$q.CommandText="SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(500))"
$folder=$q.ExecuteScalar()
if((Get-Acl $folder).Access.IdentityReference.Value -match 'Everyone|Authenticated Users|BUILTIN\\Users'){throw 'backup ACL'}
$id=[guid]::NewGuid().ToString('N')
$file=Join-Path $folder "SA02-$id.bak"
if(Test-Path $file){throw 'collision'}
$q.CommandText=@"
IF DB_ID()<>76 OR DB_NAME()<>'CounselLink_DirectorPhase29G' OR DB_ID('CounselLink_SA02_$Kind') IS NOT NULL
 OR CONNECTIONPROPERTY('net_transport')<>'Shared memory' OR @@SERVICENAME<>'SQLEXPRESS' OR SERVERPROPERTY('MachineName')<>'$env:COMPUTERNAME'
 OR (SELECT compatibility_level FROM sys.databases WHERE database_id=DB_ID())<>150
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.DirectorPhase29GDisposable' AND CONVERT(varchar(64),value)='DIRECTOR-PHASE29G-HANDSON')
 OR (SELECT COUNT(*) FROM clauth.SchemaMigration)<>21
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='021-director-cross-department' AND ScriptSha256=0x9B225BAE4968086DE1427AAC808A712262FA6997F44ED7EE4AFAC4EA5605562E)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='001-counseling-authorization' AND ScriptSha256=0xC0EE6407BFAFC725182F29981CB72E48A106083DDA03C595289DA0581E6D31DF)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='002-clinical-authorization' AND ScriptSha256=0xD98DCE453C3338247C9C8725C8CB3AE9DF6C07B1709BD46420910ECC63E92A9A)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='003-director-management' AND ScriptSha256=0xE65AF1639F5A77F2C5104A36128851EE98FB71A69C50C25D4692F243A3EB40FD)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='004-effective-scope-clinical' AND ScriptSha256=0xA693E1C9C7C746F10EA1CC1113EDB0FD7B29CB29864A0263D35A90AFEFC29A8B)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='005-operational-appointments' AND ScriptSha256=0x05EE3DD8B86F309DDDDB7E5D91F0845EDF238C2387F0E89D2FDD8F04AFFF60A1)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='006-clinical-case-responsibility' AND ScriptSha256=0x544F3192A5C0426F59D23317A8A272F20566491F5AE30D0C8E3ECB84818713B4)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='007-configurable-scheduling' AND ScriptSha256=0xAF0F83A0D6E71B9D48D99A55CD104D6805027A9DA46E7695FE83DCC3069F127A)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='008-r1a-clinical-completion-integrity' AND ScriptSha256=0x6C64297522F41F564CABEDAD37A0B1AC781E77F2671B4E13FCA0AF95E438D30D)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='009-r1b-historical-department-ownership' AND ScriptSha256=0x5F3D5FC08F48753D02E0C065827D7AE54F8E130D372FE90092E179CFC951DFB5)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='010-r4b-confirmed-transfer-authority' AND ScriptSha256=0xB380865871DD4729088DD035182C09B8BBF3F45871F876FCA48EE267D3E4CAEF)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='011-r4b-confirmed-transfer-workflow' AND ScriptSha256=0xDE39D6AECDD4252D9EA2C49776B94E57C5ACD36DD7906988957069B2271B20FE)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='012-rev11-direct-confirmed-transfer' AND ScriptSha256=0x4AE642266FA46D1A2949CD55887D5E7082372F7818E1932EE9CCAA74C8C28531)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='013-director-phase2' AND ScriptSha256=0x89F6B7C048B637860060D21ABF7C65FAEDFB08D60877E6C45296021FBF9B91D0)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='014-director-phase2-erp-boundary' AND ScriptSha256=0xD919448E267A0017937CA5C3B10515360ADDE5626683A1F8D3012FF89B597C7C)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='015-director-phase26-reads' AND ScriptSha256=0xE3E2AE7DB3FDABF7A709B31814DE58F403DEE01C99F12B2E4B22D75CBC5CB08B)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='016-director-dashboard-service-boundary' AND ScriptSha256=0x1B9EEE9D9D8C237A67561193E6CAA347194ADF8123E38E756CF7A6B4AAC80DC9)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='017-schoolwide-director' AND ScriptSha256=0xDB2B599D26282E2CD313184681EF3E570D9AB7D81CB373572D6353B6CA611735)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='018-director-dashboard-scope' AND ScriptSha256=0x8C79075CC20443DDCDDBA71C915403EB7425A33556C785CE16A7A18E890FB627)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='019-director-assignment-scope' AND ScriptSha256=0x05108E7FE4492C3807703FE60BC83173BB0A871BC99CF7519E8F155C76EB1110)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='020-director-school-model' AND ScriptSha256=0x7BF3BA8194820CA19CD0548E2B3EFC74577298FC3E0001E0407555D20BC781EB)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='021-director-cross-department' AND ScriptSha256=0x9B225BAE4968086DE1427AAC808A712262FA6997F44ED7EE4AFAC4EA5605562E)
 THROW 51001,'Source guard',1;
BACKUP DATABASE [CounselLink_DirectorPhase29G] TO DISK=@file WITH COPY_ONLY,CHECKSUM;
RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM;
DECLARE @data nvarchar(4000)=CONCAT(CONVERT(nvarchar(1000),SERVERPROPERTY('InstanceDefaultDataPath')),N'SA02_$id.mdf'),
@log nvarchar(4000)=CONCAT(CONVERT(nvarchar(1000),SERVERPROPERTY('InstanceDefaultLogPath')),N'SA02_$id.ldf');
RESTORE DATABASE [CounselLink_SA02_$Kind] FROM DISK=@file WITH CHECKSUM,RECOVERY,
MOVE 'CounselLink_Phase91B_Staging' TO @data,MOVE 'CounselLink_Phase91B_Staging_log' TO @log;
EXEC [CounselLink_SA02_$Kind].sys.sp_addextendedproperty @name='CounselLink.SA02Disposable',@value='SA02-$Kind-ISOLATED';
SELECT DB_ID('CounselLink_SA02_$Kind');
"@
[void]$q.Parameters.AddWithValue('@file',$file)
$q.ExecuteScalar()
}finally{$cn.Dispose()}
