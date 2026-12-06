IF DB_NAME()<>N'CounselLink_PhaseR4B_Verify'
 OR CONVERT(nvarchar(32),SERVERPROPERTY('ProductVersion'))<>N'15.0.2000.5'
 OR CONVERT(sysname,SERVERPROPERTY('InstanceName'))<>N'SQLEXPRESS'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('auth_scheme')),N'') NOT IN (N'NTLM',N'KERBEROS',N'NEGOTIATE')
 OR NOT EXISTS (SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150)
 OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name=N'CounselLink.CombinedSynthetic'
     AND CONVERT(varchar(36),value)='e4475aa9-0ccc-42e4-b319-960cf3ee86fd')
 OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name=N'CounselLink.R4BDisposable'
     AND CONVERT(nvarchar(64),value)=N'R4B-REV11-20261206')
 OR NOT EXISTS (SELECT 1 FROM ops.SeedManifest WHERE ManifestKey='GUIDANCE_DEMO' AND ManifestVersion=2
     AND DataSha256=0x95EB2B2A261CCD9A2CD50884929DD532AA2FB6EC9E42A26040801EA3D70CE927)
 OR NOT EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='008-r1a-clinical-completion-integrity'
     AND ScriptSha256=0x6C64297522F41F564CABEDAD37A0B1AC781E77F2671B4E13FCA0AF95E438D30D)
 OR NOT EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='009-r1b-historical-department-ownership'
     AND ScriptSha256=0x5F3D5FC08F48753D02E0C065827D7AE54F8E130D372FE90092E179CFC951DFB5)
 THROW 56520,'R4B verification target refused.',1;


