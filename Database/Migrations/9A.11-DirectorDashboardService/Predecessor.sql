IF DB_NAME()<>'CounselLink_DirectorPhase29G' OR DB_ID()<=4
 OR ISNULL(CONVERT(sysname,SERVERPROPERTY('InstanceName')),'')<>'SQLEXPRESS'
 OR ISNULL(CONVERT(int,SERVERPROPERTY('EngineEdition')),0)<>4
 OR ISNULL(CONVERT(varchar(32),SERVERPROPERTY('ProductVersion')),'')<>'15.0.2000.5'
 OR ISNULL(CONVERT(varchar(40),CONNECTIONPROPERTY('net_transport')),'')<>'Shared memory'
 OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150
    AND collation_name='SQL_Latin1_General_CP1_CI_AS' AND is_trustworthy_on=0 AND is_db_chaining_on=0)
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.DirectorPhase29GDisposable'
    AND CONVERT(varchar(64),value)='DIRECTOR-PHASE29G-HANDSON')
 OR DATABASE_PRINCIPAL_ID('cl9a_counseling_runtime') IS NULL
 OR EXISTS(
    SELECT VersionKey,ScriptSha256 FROM (VALUES
      ('012-rev11-direct-confirmed-transfer',0x4AE642266FA46D1A2949CD55887D5E7082372F7818E1932EE9CCAA74C8C28531),
      ('013-director-phase2',0x89F6B7C048B637860060D21ABF7C65FAEDFB08D60877E6C45296021FBF9B91D0),
      ('014-director-phase2-erp-boundary',0xD919448E267A0017937CA5C3B10515360ADDE5626683A1F8D3012FF89B597C7C),
      ('015-director-phase26-reads',0xE3E2AE7DB3FDABF7A709B31814DE58F403DEE01C99F12B2E4B22D75CBC5CB08B)
    ) pinned(VersionKey,ScriptSha256)
    EXCEPT SELECT VersionKey,ScriptSha256 FROM clauth.SchemaMigration)
 OR (SELECT COUNT(*) FROM sys.crypt_properties p JOIN sys.certificates c ON c.thumbprint=p.thumbprint
    WHERE c.pvt_key_encryption_type='NA' AND p.crypt_type='SPVC' AND
    ((c.name='CL_DirectorPhase2ErpCert' AND p.major_id IN
       (OBJECT_ID('clauth.SearchDirectorEmployees'),OBJECT_ID('clauth.SetDirectorPersonnel'),OBJECT_ID('clauth.ReadDirectorReportOptions')))
      OR (c.name='CL_DirectorPhase26ReadCert' AND p.major_id IN
       (OBJECT_ID('clauth.ReadDirectorDashboardReport'),OBJECT_ID('clauth.ReadDirectorActiveCases')))))<>5
 THROW 56600,'Director dashboard authorization predecessor differs.',1;
EXECUTE AS USER='cl_r4b_counseling';
DECLARE @Forbidden bit=CONVERT(bit,CASE WHEN EXISTS (
    SELECT 1 FROM sys.fn_my_permissions('directory.EmployeeServicePeriod','OBJECT') WHERE permission_name='SELECT'
    UNION ALL
    SELECT 1 FROM sys.fn_my_permissions('directory.Office','OBJECT') WHERE permission_name='SELECT'
) THEN 1 ELSE 0 END);
REVERT;
IF @Forbidden=1 THROW 56600,'Counseling has an unexpected direct ERP directory permission.',1;
