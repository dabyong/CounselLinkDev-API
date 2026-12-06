IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>12
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='011-r4b-confirmed-transfer-workflow'
     AND ScriptSha256=$(LegacyWorkflowHash))
 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='012-rev11-direct-confirmed-transfer'
     AND ScriptSha256=$(PackageHash))
 THROW 56539,'Direct transfer receipt chain differs.',1;
:r .\VerifyLegacyAuthority.sql
IF EXISTS (SELECT 1 FROM (VALUES
    ('clauth.AppendConfirmedTransferEvent',0xA768EF5E617BAB6DA79C1B7F61ED80AC2ADAF9744ED3708369AD25A7324CA81E),
    ('clauth.ChangeSchedule',0x7BC3A6DC91B0E243BF4BA21D7745069EFF8B56DFCDA556E9E76F5961037BEF9E),
    ('clauth.CheckDirectConfirmedTransferAuthority',0xA75C0272CB4A4F9E4C785A6988876A1FEA66BE9D5DE9A921A6203E67EF873E6A),
    ('clauth.ConfirmedTransferHasConflict',0xD8814638CE6B36669D6C4CA32CF6BB2EE09A9829FCD86C50D9EAE4A3CC296EB1),
    ('clauth.CreateConfirmedTransfer',0xA565ABB92835F3535CC6E29322A2CDB5E6BDDCEADB09DC6178565FED5F184921),
    ('clauth.DecideConfirmedTransfer',0xC5BE01965D495124D5CF4AF8B5CBA28D88B59720CA6CD16237208F4E548AFB30),
    ('clauth.ExecuteDirectConfirmedTransfer',0x541AB640F45319D66E5668AF4393F6FA28174EC5A52FA0394F0176E85F6B4372),
    ('clauth.LockConfirmedTransfer',0xBFDBBA6ECEF2C9B7F864B310335A3CB5E1354B164B15E96A5FAA8E249AE2ED93),
    ('clauth.ReadConfirmedTransferNotices',0x592CCF6A46E8818E01461521731A51FC99A82BDB73E7E4FE5267B301908FC63B),
    ('clauth.ReadConfirmedTransferReconcile',0x549189758BD14BE405D7EA14C5F65C04AAF2326B4304839696CBB754178785B8),
    ('clauth.ReadConfirmedTransfers',0x0345DEC99568E55F7F792A5F8A3D0385229B855F4B9DD973AE37ACB537636EA0),
    ('clauth.ReadDirectConfirmedTransferNotices',0xD7E44CA9C0A2937A178611E6EF0EB9936F45CE9B3082FAE650C07386FC5149CB),
    ('clauth.ReadDirectConfirmedTransfers',0x65828EFDBBC5E1DB28EC3A82C1D24355A364455C8AD1E98DD03A7A6123A15882),
    ('clauth.ScheduleReservations',0x9F72B18BA73E389BE481502657627D44A5EDEB0B80F16E50CCE87C61085EF7DF),
    ('dbo.spCL_ValidateBooking',0x42F6B42C7FB355CA0374ED09CDCBC6854D77B2971946BC417C74992EC5E536A4)
) expected(Name,DefinitionHash)
LEFT JOIN sys.sql_modules m ON m.object_id=OBJECT_ID(expected.Name)
WHERE ISNULL(HASHBYTES('SHA2_256',TRIM(CHAR(10) FROM REPLACE(CASE WHEN LEFT(m.definition,6)='ALTER '
    THEN STUFF(m.definition,1,5,'CREATE') ELSE m.definition END,CHAR(13),''))),0x)<>expected.DefinitionHash
 OR m.uses_ansi_nulls<>1 OR m.uses_quoted_identifier<>1 OR m.execute_as_principal_id IS NOT NULL)
 THROW 56539,'Direct or retained workflow definition differs.',1;
IF NOT EXISTS(SELECT 1 FROM sys.crypt_properties c JOIN sys.certificates cert ON cert.thumbprint=c.thumbprint
 WHERE c.major_id=OBJECT_ID('clauth.CheckDirectConfirmedTransferAuthority') AND cert.name='CL_REV11_DirectAuthorityCert'
 AND cert.pvt_key_encryption_type='NA' AND c.crypt_type='SPVC')
 OR (SELECT COUNT(*) FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('CL_REV11_DirectAuthoritySigner'))<>44
 OR EXISTS(SELECT 1 FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('CL_REV11_DirectAuthoritySigner')
    AND (permission_name<>'SELECT' OR class<>1 OR minor_id=0 OR state<>'G'))
 OR EXISTS(SELECT 1 FROM sys.database_role_members WHERE member_principal_id=USER_ID('CL_REV11_DirectAuthoritySigner'))
 OR EXISTS(SELECT 1 FROM (VALUES
    ('auth.Account','AccountId'),
    ('auth.Account','EmployeeId'),
    ('auth.Account','StudentId'),
    ('auth.Account','State'),
    ('auth.Account','Generation'),
    ('auth.Session','SessionId'),
    ('auth.Session','AccountId'),
    ('auth.Session','Generation'),
    ('auth.Session','RevokedUtc'),
    ('auth.Session','DeadlineUtc'),
    ('auth.Session','LastActiveUtc'),
    ('auth.SessionGrant','SessionId'),
    ('auth.SessionGrant','Audience'),
    ('auth.SessionGrant','Issued'),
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
 WHERE NOT EXISTS(SELECT 1 FROM sys.database_permissions p JOIN sys.columns c ON c.object_id=p.major_id AND c.column_id=p.minor_id
   WHERE p.grantee_principal_id=USER_ID('CL_REV11_DirectAuthoritySigner') AND p.major_id=OBJECT_ID(expected.ObjectName)
   AND c.name=expected.ColumnName AND p.class=1 AND p.permission_name='SELECT' AND p.state='G'))
 THROW 56539,'Direct authority signature or narrow column permission inventory differs.',1;
IF EXISTS(SELECT 1 FROM sys.database_permissions WHERE grantee_principal_id IN(0,USER_ID('cl9a_counseling_runtime'),USER_ID('cl9a_erp_runtime'))
 AND class=1 AND major_id IN(OBJECT_ID('clauth.CheckDirectConfirmedTransferAuthority'),
    OBJECT_ID('clauth.CreateConfirmedTransfer'),OBJECT_ID('clauth.DecideConfirmedTransfer'),
    OBJECT_ID('clauth.ReadConfirmedTransfers'),OBJECT_ID('clauth.ReadConfirmedTransferNotices'),OBJECT_ID('clauth.ReadConfirmedTransferReconcile'),
    OBJECT_ID('clauth.DirectConfirmedTransfer'),OBJECT_ID('clauth.DirectConfirmedTransferNotice')))
 THROW 56539,'Legacy or internal direct authority/data privileges remain accessible.',1;
IF (SELECT COUNT(*) FROM sys.database_permissions WHERE grantee_principal_id=USER_ID('cl9a_counseling_runtime') AND class=1 AND minor_id=0
    AND permission_name='EXECUTE' AND state='G' AND major_id IN(OBJECT_ID('clauth.ExecuteDirectConfirmedTransfer'),
       OBJECT_ID('clauth.ReadDirectConfirmedTransfers'),OBJECT_ID('clauth.ReadDirectConfirmedTransferNotices')))<>3
 OR EXISTS(SELECT 1 FROM sys.database_permissions WHERE grantee_principal_id IN(0,USER_ID('cl9a_erp_runtime')) AND class=1
    AND major_id IN(OBJECT_ID('clauth.ExecuteDirectConfirmedTransfer'),OBJECT_ID('clauth.ReadDirectConfirmedTransfers'),
                    OBJECT_ID('clauth.ReadDirectConfirmedTransferNotices')))
 THROW 56539,'Direct transfer entry point grants differ.',1;
IF EXISTS(SELECT 1 FROM clauth.ConfirmedTransferProposal WHERE State IN ('AwaitingCounselor','AwaitingStudent'))
 OR EXISTS(SELECT 1 FROM clauth.DirectConfirmedTransfer t
     WHERE NOT EXISTS(SELECT 1 FROM clauth.AppointmentOwnerEvent o WHERE o.Id=t.OwnerEventId AND o.AppointmentId=t.AppointmentId
       AND o.AccountId=t.DirectorAccount AND o.RequestId=t.RequestId AND o.PreviousOwner=t.PreviousOwner AND o.NewOwner=t.NewOwner)
       OR NOT EXISTS(SELECT 1 FROM clauth.DirectorCommandReceipt r WHERE r.AccountId=t.DirectorAccount AND r.RequestId=t.RequestId
           AND JSON_VALUE(r.ResultJson,'$.transferId')=LOWER(CONVERT(char(36),t.TransferId))
           AND JSON_VALUE(r.ResultJson,'$.outcome')='Committed')
       OR NOT EXISTS(SELECT 1 FROM clauth.DirectorAuditEvent a WHERE a.AccountId=t.DirectorAccount AND a.RequestId=t.RequestId
           AND a.Operation='execute_confirmed_transfer' AND a.ReasonCode=t.ReasonCode AND a.Department=t.Department AND a.SchoolYear=t.SchoolYear)
       OR (SELECT COUNT(*) FROM clauth.DirectConfirmedTransferNotice n WHERE n.TransferId=t.TransferId)<>3
       OR NOT EXISTS(SELECT 1 FROM clauth.DirectConfirmedTransferNotice n JOIN clauth.AppointmentScopeEvidence e ON e.AppointmentId=t.AppointmentId
            WHERE n.TransferId=t.TransferId AND n.Audience='student' AND n.Recipient=e.StudentId AND n.StudentAccount=e.StudentAccount)
       OR NOT EXISTS(SELECT 1 FROM clauth.DirectConfirmedTransferNotice n WHERE n.TransferId=t.TransferId AND n.Audience='counselor' AND n.Recipient=t.PreviousOwner)
       OR NOT EXISTS(SELECT 1 FROM clauth.DirectConfirmedTransferNotice n WHERE n.TransferId=t.TransferId AND n.Audience='counselor' AND n.Recipient=t.NewOwner))
 THROW 56539,'Legacy open state or direct receipt/audit/notice integrity differs.',1;
