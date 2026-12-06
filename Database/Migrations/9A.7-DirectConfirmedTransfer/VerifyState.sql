IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>12 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration
 WHERE VersionKey='011-r4b-confirmed-transfer-workflow' AND ScriptSha256=$(PackageHash))
 THROW 56539,'Pinned workflow receipt differs.',1;
IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='012-rev11-direct-confirmed-transfer'
    AND ScriptSha256=$(DirectPackageHash)) THROW 56539,'Direct transfer receipt differs.',1;

IF EXISTS (SELECT 1 FROM (VALUES
    ('clauth.CheckDirectConfirmedTransferAuthority',0x0E4CF636C3EFC56884821FC41D61BF2304D48E205AEAF04B14C4F478249A2A78),
    ('clauth.ExecuteConfirmedTransfer',0x8FAAD46F4F0ABB0EB634BA7848DF1194869AC3616EF875E12AC9364D69959A80),
    ('clauth.ReadDirectConfirmedTransferHistory',0x03D5A2DDB625F7B9A97AE9940077CA21DACB75815F0046C4B6AB6C8916784C44),
    ('clauth.ReadDirectConfirmedTransferNotices',0x64B0FFED1A702D1C76232CB8A29BEA4367CEE532F1A2EA8145EE722FBD174BC2),
    ('clauth.ScheduleReservations',0x9F72B18BA73E389BE481502657627D44A5EDEB0B80F16E50CCE87C61085EF7DF),
    ('dbo.spCL_ValidateBooking',0x42F6B42C7FB355CA0374ED09CDCBC6854D77B2971946BC417C74992EC5E536A4),
    ('clauth.ChangeSchedule',0x7BC3A6DC91B0E243BF4BA21D7745069EFF8B56DFCDA556E9E76F5961037BEF9E),
    ('clauth.AppendConfirmedTransferEvent',0xA768EF5E617BAB6DA79C1B7F61ED80AC2ADAF9744ED3708369AD25A7324CA81E),
    ('clauth.ConfirmedTransferHasConflict',0xD8814638CE6B36669D6C4CA32CF6BB2EE09A9829FCD86C50D9EAE4A3CC296EB1),
    ('clauth.CreateConfirmedTransfer',0xA565ABB92835F3535CC6E29322A2CDB5E6BDDCEADB09DC6178565FED5F184921),
    ('clauth.DecideConfirmedTransfer',0xC5BE01965D495124D5CF4AF8B5CBA28D88B59720CA6CD16237208F4E548AFB30),
    ('clauth.LockConfirmedTransfer',0xBFDBBA6ECEF2C9B7F864B310335A3CB5E1354B164B15E96A5FAA8E249AE2ED93),
    ('clauth.ReadConfirmedTransferNotices',0x592CCF6A46E8818E01461521731A51FC99A82BDB73E7E4FE5267B301908FC63B),
    ('clauth.ReadConfirmedTransferReconcile',0x549189758BD14BE405D7EA14C5F65C04AAF2326B4304839696CBB754178785B8),
    ('clauth.ReadConfirmedTransfers',0x0345DEC99568E55F7F792A5F8A3D0385229B855F4B9DD973AE37ACB537636EA0)
) expected(Name,DefinitionHash)
LEFT JOIN sys.sql_modules m ON m.object_id=OBJECT_ID(expected.Name)
WHERE ISNULL(HASHBYTES('SHA2_256',TRIM(CHAR(10) FROM REPLACE(CASE WHEN LEFT(m.definition,6)='ALTER '
    THEN STUFF(m.definition,1,5,'CREATE') ELSE m.definition END,CHAR(13),''))),0x)<>expected.DefinitionHash
 OR m.uses_ansi_nulls<>1 OR m.uses_quoted_identifier<>1 OR m.execute_as_principal_id IS NOT NULL)
 THROW 56539,'Workflow module definition differs.',1;
IF EXISTS(SELECT 1 FROM sys.database_permissions WHERE major_id=OBJECT_ID('clauth.CheckConfirmedTransferAuthority')
 AND permission_name='EXECUTE' AND grantee_principal_id IN (0,USER_ID('cl9a_counseling_runtime'),USER_ID('cl9a_erp_runtime')))
 THROW 56539,'Direct execution of the authority bridge is forbidden.',1;

IF NOT EXISTS (SELECT 1 FROM sys.crypt_properties c JOIN sys.certificates cert ON cert.thumbprint=c.thumbprint
    WHERE c.major_id=OBJECT_ID('clauth.CheckDirectConfirmedTransferAuthority') AND cert.name='CL_REV11_AuthorityCert'
      AND cert.pvt_key_encryption_type='NA' AND c.crypt_type='SPVC')
 OR EXISTS (SELECT 1 FROM sys.database_permissions WHERE major_id=OBJECT_ID('clauth.CheckDirectConfirmedTransferAuthority')
    AND permission_name='EXECUTE' AND grantee_principal_id IN (0,USER_ID('cl9a_counseling_runtime'),USER_ID('cl9a_erp_runtime')))
 OR EXISTS (SELECT 1 FROM sys.database_role_members WHERE member_principal_id=USER_ID('CL_REV11_AuthoritySigner'))
 THROW 56539,'Direct transfer signer or signature boundary differs.',1;
IF EXISTS(SELECT 1 FROM (VALUES
    ('auth.Account','AccountId'),
    ('auth.Account','EmployeeId'),
    ('auth.Account','StudentId'),
    ('auth.Account','State'),
    ('[identity].UserAccount','AccountID'),
    ('[identity].UserAccount','AccountStatus'),
    ('[identity].AccountRole','AccountID'),
    ('[identity].AccountRole','RoleCode'),
    ('directory.EmployeeServicePeriod','EmployeeID'),
    ('directory.EmployeeServicePeriod','OfficeID'),
    ('directory.EmployeeServicePeriod','EffectiveFrom'),
    ('directory.EmployeeServicePeriod','EffectiveTo'),
    ('directory.EmployeeServicePeriod','EmploymentStatus'),
    ('directory.Office','OfficeID'),
    ('directory.Office','OfficeCode'),
    ('directory.Office','IsActive'),
    ('academic.Enrollment','EnrollmentID'),
    ('academic.Enrollment','IDNumber'),
    ('academic.Enrollment','PeriodID'),
    ('academic.Enrollment','ProgramID'),
    ('academic.Enrollment','GradeOrYearLevel'),
    ('academic.Enrollment','StatusCode'),
    ('academic.AcademicPeriod','PeriodID'),
    ('academic.AcademicPeriod','SchoolYearID'),
    ('academic.AcademicPeriod','StartDate'),
    ('academic.AcademicPeriod','EndDate'),
    ('academic.SchoolYear','SchoolYearID'),
    ('academic.SchoolYear','StartYear'),
    ('academic.SchoolYear','StartDate'),
    ('academic.Program','ProgramID'),
    ('academic.Program','DepartmentID'),
    ('academic.Program','ProgramCode'),
    ('academic.Department','DepartmentID'),
    ('academic.Department','DepartmentCode')
) expected(ObjectName,ColumnName)
LEFT JOIN sys.columns c ON c.object_id=OBJECT_ID(expected.ObjectName) AND c.name=expected.ColumnName
LEFT JOIN sys.database_permissions p ON p.major_id=c.object_id AND p.minor_id=c.column_id
    AND p.class=1 AND p.grantee_principal_id=USER_ID('CL_REV11_AuthoritySigner')
    AND p.permission_name='SELECT' AND p.state='G'
WHERE p.major_id IS NULL)
 OR (SELECT COUNT(*) FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('CL_REV11_AuthoritySigner'))<>34
 THROW 56539,'Direct transfer signer column grants differ.',1;

IF EXISTS(SELECT 1 FROM (VALUES
    ('clauth.CreateConfirmedTransfer'),('clauth.DecideConfirmedTransfer'),('clauth.ReadConfirmedTransfers'),
    ('clauth.ReadConfirmedTransferNotices'),('clauth.ReadConfirmedTransferReconcile')
) retired(ModuleName) JOIN sys.database_permissions p ON p.major_id=OBJECT_ID(retired.ModuleName)
WHERE p.permission_name='EXECUTE' AND p.state IN ('G','W') AND p.grantee_principal_id IN
    (0,USER_ID('cl9a_counseling_runtime'),USER_ID('cl9a_erp_runtime')))
 OR EXISTS(SELECT 1 FROM (VALUES
    ('clauth.ExecuteConfirmedTransfer'),('clauth.ReadDirectConfirmedTransferHistory'),('clauth.ReadDirectConfirmedTransferNotices')
) serving(ModuleName)
WHERE NOT EXISTS(SELECT 1 FROM sys.database_permissions p WHERE p.major_id=OBJECT_ID(serving.ModuleName)
    AND p.permission_name='EXECUTE' AND p.state='G' AND p.grantee_principal_id=USER_ID('cl9a_counseling_runtime'))
 OR EXISTS(SELECT 1 FROM sys.database_permissions p WHERE p.major_id=OBJECT_ID(serving.ModuleName)
    AND p.permission_name='EXECUTE' AND p.state IN ('G','W') AND p.grantee_principal_id IN (0,USER_ID('cl9a_erp_runtime'))))
 THROW 56539,'Direct or retired transfer serving privileges differ.',1;
