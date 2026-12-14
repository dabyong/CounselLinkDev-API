IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>14
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='013-director-phase2'
    AND ScriptSha256=0x89F6B7C048B637860060D21ABF7C65FAEDFB08D60877E6C45296021FBF9B91D0)
 OR CERT_ID('CL_DirectorPhase26ReadCert') IS NOT NULL
 OR USER_ID('CL_DirectorPhase26ReadSigner') IS NOT NULL
 THROW 56600,'Director Phase 2.6 predecessor differs.',1;
IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='014-director-phase2-erp-boundary'
    AND ScriptSha256=0xD919448E267A0017937CA5C3B10515360ADDE5626683A1F8D3012FF89B597C7C)
 OR (SELECT COUNT(*) FROM sys.crypt_properties p JOIN sys.certificates c ON c.thumbprint=p.thumbprint
     WHERE c.name='CL_DirectorPhase2ErpCert' AND c.pvt_key_encryption_type='NA' AND p.crypt_type='SPVC'
       AND p.major_id IN (OBJECT_ID('clauth.SearchDirectorEmployees'),OBJECT_ID('clauth.SetDirectorPersonnel'),
         OBJECT_ID('clauth.ReadDirectorDashboardReport'),OBJECT_ID('clauth.ReadDirectorReportOptions'),
         OBJECT_ID('clauth.ReadDirectorActiveCases')))<>5
 OR (SELECT COUNT(*) FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('CL_DirectorPhase2ErpSigner'))<>32
 OR EXISTS(SELECT 1 FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('CL_DirectorPhase2ErpSigner')
       AND (class<>1 OR minor_id<=0 OR permission_name<>'SELECT' OR state<>'G'))
 OR EXISTS(SELECT 1 FROM sys.database_role_members WHERE member_principal_id=USER_ID('CL_DirectorPhase2ErpSigner'))
 THROW 56600,'Director Phase 2 ERP signature boundary differs.',1;
