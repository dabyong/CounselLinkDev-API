IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>15
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='013-director-phase2'
    AND ScriptSha256=0x89F6B7C048B637860060D21ABF7C65FAEDFB08D60877E6C45296021FBF9B91D0)
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='015-director-phase26-reads'
    AND ScriptSha256=$(PackageHash))
 THROW 56600,'Director Phase 2.6 receipt chain differs.',1;
IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='014-director-phase2-erp-boundary'
    AND ScriptSha256=0xD919448E267A0017937CA5C3B10515360ADDE5626683A1F8D3012FF89B597C7C)
 OR (SELECT COUNT(*) FROM sys.crypt_properties p JOIN sys.certificates c ON c.thumbprint=p.thumbprint
     WHERE c.name='CL_DirectorPhase2ErpCert' AND c.pvt_key_encryption_type='NA' AND p.crypt_type='SPVC'
       AND p.major_id IN (OBJECT_ID('clauth.SearchDirectorEmployees'),OBJECT_ID('clauth.SetDirectorPersonnel'),
         OBJECT_ID('clauth.ReadDirectorReportOptions')))<>3
 OR (SELECT COUNT(*) FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('CL_DirectorPhase2ErpSigner'))<>32
 OR EXISTS(SELECT 1 FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('CL_DirectorPhase2ErpSigner')
       AND (class<>1 OR minor_id<=0 OR permission_name<>'SELECT' OR state<>'G'))
 OR EXISTS(SELECT 1 FROM sys.database_role_members WHERE member_principal_id=USER_ID('CL_DirectorPhase2ErpSigner'))
 THROW 56600,'Director Phase 2 ERP signature boundary differs.',1;


DECLARE @Expected table (ObjectId int NOT NULL,ColumnId int NOT NULL,PRIMARY KEY (ObjectId,ColumnId));
INSERT @Expected VALUES
    (OBJECT_ID('directory.Student'),COLUMNPROPERTY(OBJECT_ID('directory.Student'),'IDNumber','ColumnId')),
    (OBJECT_ID('directory.Student'),COLUMNPROPERTY(OBJECT_ID('directory.Student'),'PersonID','ColumnId')),
    (OBJECT_ID('directory.Person'),COLUMNPROPERTY(OBJECT_ID('directory.Person'),'PersonID','ColumnId')),
    (OBJECT_ID('directory.Person'),COLUMNPROPERTY(OBJECT_ID('directory.Person'),'GenderCode','ColumnId')),
    (OBJECT_ID('academic.Enrollment'),COLUMNPROPERTY(OBJECT_ID('academic.Enrollment'),'EnrollmentID','ColumnId')),
    (OBJECT_ID('academic.Enrollment'),COLUMNPROPERTY(OBJECT_ID('academic.Enrollment'),'IDNumber','ColumnId')),
    (OBJECT_ID('academic.Enrollment'),COLUMNPROPERTY(OBJECT_ID('academic.Enrollment'),'SectionID','ColumnId')),
    (OBJECT_ID('academic.ClassSection'),COLUMNPROPERTY(OBJECT_ID('academic.ClassSection'),'SectionID','ColumnId')),
    (OBJECT_ID('academic.ClassSection'),COLUMNPROPERTY(OBJECT_ID('academic.ClassSection'),'SectionCode','ColumnId'));
INSERT @Expected VALUES
    (OBJECT_ID('academic.SchoolYear'),COLUMNPROPERTY(OBJECT_ID('academic.SchoolYear'),'StartYear','ColumnId')),
    (OBJECT_ID('academic.SchoolYear'),COLUMNPROPERTY(OBJECT_ID('academic.SchoolYear'),'StartDate','ColumnId')),
    (OBJECT_ID('academic.SchoolYear'),COLUMNPROPERTY(OBJECT_ID('academic.SchoolYear'),'EndDate','ColumnId'));
DECLARE @Signer int=USER_ID('CL_DirectorPhase26ReadSigner');
IF @Signer IS NULL
 OR (SELECT COUNT(*) FROM sys.crypt_properties p JOIN sys.certificates c ON c.thumbprint=p.thumbprint
     WHERE c.name='CL_DirectorPhase26ReadCert' AND c.pvt_key_encryption_type='NA' AND p.crypt_type='SPVC')<>2
 OR (SELECT COUNT(*) FROM sys.crypt_properties p JOIN sys.certificates c ON c.thumbprint=p.thumbprint
     WHERE c.name='CL_DirectorPhase26ReadCert' AND p.crypt_type='SPVC'
       AND p.major_id IN (OBJECT_ID('clauth.ReadDirectorDashboardReport'),OBJECT_ID('clauth.ReadDirectorActiveCases')))<>2
 OR (SELECT COUNT(*) FROM sys.database_permissions WHERE grantee_principal_id=@Signer)<>(SELECT COUNT(*) FROM @Expected)
 OR EXISTS(SELECT ObjectId,ColumnId FROM @Expected EXCEPT SELECT major_id,minor_id FROM sys.database_permissions
       WHERE grantee_principal_id=@Signer AND class=1 AND permission_name='SELECT' AND state='G')
 OR EXISTS(SELECT 1 FROM sys.database_role_members WHERE member_principal_id=@Signer)
 THROW 56600,'Director Phase 2.6 signature boundary differs.',1;
