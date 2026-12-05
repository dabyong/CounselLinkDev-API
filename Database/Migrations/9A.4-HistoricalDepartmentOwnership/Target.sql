IF DB_NAME()<>'CounselLink_PhaseR1B_Verify'
 OR CONVERT(sysname,SERVERPROPERTY('InstanceName'))<>'SQLEXPRESS'
 OR CONVERT(varchar(32),SERVERPROPERTY('ProductVersion'))<>'15.0.2000.5'
 OR (SELECT compatibility_level FROM sys.databases WHERE database_id=DB_ID())<>150
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),'')<>'Shared memory'
 OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.CombinedSynthetic' AND CONVERT(varchar(36),value)='e4475aa9-0ccc-42e4-b319-960cf3ee86fd')
 OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.RuntimeBoundary' AND CONVERT(varchar(16),value)='9A.1B')
 OR NOT EXISTS (SELECT 1 FROM ops.SeedManifest WHERE ManifestKey='GUIDANCE_DEMO' AND ManifestVersion=2 AND DataSha256=0x95EB2B2A261CCD9A2CD50884929DD532AA2FB6EC9E42A26040801EA3D70CE927)
 OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.R1ADisposable'
                AND CONVERT(nvarchar(64),value)=N'R1A-BR10-20261205')
 OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.R1BDisposable'
                AND CONVERT(nvarchar(64),value)=N'R1B-BR010203-20261205')
 THROW 56220,'R1B disposable fixture target refused.',1;
