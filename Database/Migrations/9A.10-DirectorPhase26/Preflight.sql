IF DB_NAME()<>N'CounselLink_DirectorPhase26_Final'
 OR ISNULL(CONVERT(sysname,SERVERPROPERTY('InstanceName')),'')<>'SQLEXPRESS'
 OR ISNULL(CONVERT(varchar(32),SERVERPROPERTY('ProductVersion')),'')<>'15.0.2000.5'
 OR ISNULL(CONVERT(varchar(40),CONNECTIONPROPERTY('net_transport')),'')<>'Shared memory'
 OR ISNULL(CONVERT(varchar(40),CONNECTIONPROPERTY('auth_scheme')),'') NOT IN ('NTLM','KERBEROS','NEGOTIATE')
 OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150)
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.DirectorPhase2Disposable'
    AND CONVERT(varchar(64),value)='DIRECTOR-PHASE2-012')
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.CumulativeDisposable'
    AND CONVERT(varchar(64),value)='REV11-CONSOLIDATED-20261207')
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.DirectorPhase26Disposable'
    AND CONVERT(varchar(64),value)='DIRECTOR-PHASE26-014')
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='012-rev11-direct-confirmed-transfer'
    AND ScriptSha256=0x4AE642266FA46D1A2949CD55887D5E7082372F7818E1932EE9CCAA74C8C28531)
 THROW 56600,'Director Phase 2.6 requires the dedicated disposable catalog.',1;
GO
