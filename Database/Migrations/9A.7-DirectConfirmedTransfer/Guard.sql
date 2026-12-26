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



IF NOT EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='010-r4b-confirmed-transfer-authority'
 AND ScriptSha256=0xB380865871DD4729088DD035182C09B8BBF3F45871F876FCA48EE267D3E4CAEF)
 OR NOT EXISTS (SELECT 1 FROM sys.crypt_properties c JOIN sys.certificates cert ON cert.thumbprint=c.thumbprint
 WHERE c.major_id=OBJECT_ID('clauth.CheckConfirmedTransferAuthority') AND cert.name='CL_R4B_AuthorityCert'
 AND cert.pvt_key_encryption_type='NA' AND c.crypt_type='SPVC')
 OR ISNULL(HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('clauth.CheckConfirmedTransferAuthority')),CHAR(13),'')),0x)
 <>0x8C08C64600D15EC1571699DB8D9E92F35310DC97A94FC6806560479F3D91B966
 THROW 56539,'R4B workflow requires the verified authority foundation.',1;

IF NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.REV11DirectDisposable'
 AND CONVERT(varchar(64),value)='REV11-DIRECT-012')
 OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND is_trustworthy_on=0 AND is_db_chaining_on=0
   AND containment=0 AND snapshot_isolation_state=0 AND is_read_committed_snapshot_on=0)
 THROW 56539,'Direct transfer disposable clone marker or boundary refused.',1;
