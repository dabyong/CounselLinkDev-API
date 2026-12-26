IF NOT EXISTS (SELECT 1 FROM sys.tables WHERE object_id=OBJECT_ID('clauth.ConfirmedTransferProposal'))
 OR NOT EXISTS (SELECT 1 FROM sys.sql_modules WHERE object_id=OBJECT_ID('clauth.CheckConfirmedTransferAuthority')
    AND uses_ansi_nulls=1 AND uses_quoted_identifier=1 AND execute_as_principal_id IS NULL
    AND HASHBYTES('SHA2_256',REPLACE(definition,CHAR(13),''))=$(LegacyAuthorityHash))
 OR NOT EXISTS (SELECT 1 FROM sys.crypt_properties c JOIN sys.certificates cert ON cert.thumbprint=c.thumbprint
    WHERE c.major_id=OBJECT_ID('clauth.CheckConfirmedTransferAuthority') AND cert.name='CL_R4B_AuthorityCert'
      AND cert.pvt_key_encryption_type='NA' AND c.crypt_type='SPVC')
 OR (SELECT COUNT(*) FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('CL_R4B_AuthoritySigner'))<>34
 OR EXISTS (SELECT 1 FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('CL_R4B_AuthoritySigner')
    AND (permission_name<>'SELECT' OR class<>1 OR minor_id=0 OR state<>'G'))
 OR EXISTS (SELECT 1 FROM sys.database_permissions WHERE major_id=OBJECT_ID('clauth.CheckConfirmedTransferAuthority')
    AND permission_name='EXECUTE' AND grantee_principal_id IN (USER_ID('cl9a_counseling_runtime'),USER_ID('cl9a_erp_runtime'),0))
 THROW 56537,'Transfer authority module, signature or privilege boundary differs.',1;
