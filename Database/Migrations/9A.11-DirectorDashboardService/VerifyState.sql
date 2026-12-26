DECLARE @Procedure int=OBJECT_ID('clauth.CheckDirectorDashboardService','P'),
        @Signer int=USER_ID('CL_DirectorDashboardServiceSigner'),
        @Role int=DATABASE_PRINCIPAL_ID('cl9a_counseling_runtime');
IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>16
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='016-director-dashboard-service-boundary'
       AND ScriptSha256=$(PackageHash))
 OR @Procedure IS NULL OR @Signer IS NULL OR @Role IS NULL
 OR HASHBYTES('SHA2_256',CONVERT(varbinary(max),TRIM(CHAR(10)+CHAR(32) FROM REPLACE(OBJECT_DEFINITION(@Procedure),CHAR(13),''))))
      <>$(DefinitionHash)
 OR NOT EXISTS(SELECT 1 FROM sys.certificates c JOIN sys.database_principals u ON u.sid=c.sid
      WHERE c.name='CL_DirectorDashboardServiceCert' AND c.pvt_key_encryption_type='NA'
      AND u.principal_id=@Signer AND u.type='C')
 OR (SELECT COUNT(*) FROM sys.crypt_properties p JOIN sys.certificates c ON p.thumbprint=c.thumbprint
      WHERE c.name='CL_DirectorDashboardServiceCert' AND p.crypt_type='SPVC' AND p.class=1 AND p.major_id=@Procedure)<>1
 OR (SELECT COUNT(*) FROM sys.crypt_properties p JOIN sys.certificates c ON p.thumbprint=c.thumbprint
      WHERE c.name='CL_DirectorDashboardServiceCert')<>1
 OR EXISTS(SELECT 1 FROM sys.database_role_members WHERE member_principal_id=@Signer)
 OR (SELECT COUNT(*) FROM sys.database_permissions WHERE class=1 AND major_id=@Procedure)<>1
 OR NOT EXISTS(SELECT 1 FROM sys.database_permissions WHERE class=1 AND major_id=@Procedure AND minor_id=0
      AND grantee_principal_id=@Role AND permission_name='EXECUTE' AND state='G')
 THROW 56600,'Director dashboard authorization object, signature or execute permission differs.',1;
DECLARE @Columns table (ObjectId int NOT NULL,ColumnId int NOT NULL,PRIMARY KEY (ObjectId,ColumnId));
INSERT @Columns SELECT OBJECT_ID('directory.EmployeeServicePeriod'),
       COLUMNPROPERTY(OBJECT_ID('directory.EmployeeServicePeriod'),v.Name,'ColumnId')
 FROM (VALUES ('EmployeeID'),('OfficeID'),('EffectiveFrom'),('EffectiveTo'),('EmploymentStatus')) v(Name);
INSERT @Columns SELECT OBJECT_ID('directory.Office'),COLUMNPROPERTY(OBJECT_ID('directory.Office'),v.Name,'ColumnId')
 FROM (VALUES ('OfficeID'),('OfficeCode'),('IsActive')) v(Name);
IF (SELECT COUNT(*) FROM sys.database_permissions WHERE grantee_principal_id=@Signer)<>8
 OR EXISTS(SELECT ObjectId,ColumnId FROM @Columns EXCEPT SELECT major_id,minor_id FROM sys.database_permissions
      WHERE grantee_principal_id=@Signer AND class=1 AND permission_name='SELECT' AND state='G')
 THROW 56600,'Director dashboard authorization signer permissions differ.',1;
