IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>11 OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration
 WHERE VersionKey='011-r4b-confirmed-transfer-workflow' AND ScriptSha256=$(LegacyWorkflowHash))
 THROW 56539,'Workflow receipt differs.',1;

IF EXISTS (SELECT 1 FROM (VALUES
    ('clauth.AppendConfirmedTransferEvent',0xA768EF5E617BAB6DA79C1B7F61ED80AC2ADAF9744ED3708369AD25A7324CA81E),
    ('clauth.ChangeSchedule',0xC925B081A1480E0454F64E2241D50F0F1F504253FF213103FAED61D20A2ECD2D),
    ('clauth.ConfirmedTransferHasConflict',0xD8814638CE6B36669D6C4CA32CF6BB2EE09A9829FCD86C50D9EAE4A3CC296EB1),
    ('clauth.CreateConfirmedTransfer',0xA565ABB92835F3535CC6E29322A2CDB5E6BDDCEADB09DC6178565FED5F184921),
    ('clauth.DecideConfirmedTransfer',0xC5BE01965D495124D5CF4AF8B5CBA28D88B59720CA6CD16237208F4E548AFB30),
    ('clauth.LockConfirmedTransfer',0xBFDBBA6ECEF2C9B7F864B310335A3CB5E1354B164B15E96A5FAA8E249AE2ED93),
    ('clauth.ReadConfirmedTransferNotices',0x592CCF6A46E8818E01461521731A51FC99A82BDB73E7E4FE5267B301908FC63B),
    ('clauth.ReadConfirmedTransferReconcile',0x549189758BD14BE405D7EA14C5F65C04AAF2326B4304839696CBB754178785B8),
    ('clauth.ReadConfirmedTransfers',0x0345DEC99568E55F7F792A5F8A3D0385229B855F4B9DD973AE37ACB537636EA0),
    ('clauth.ScheduleReservations',0xB41160BFE73236898868EB4377871B05D8CED65839C3D5FC561932ACA2B771C2),
    ('dbo.spCL_ValidateBooking',0x99E2FDF970302A9D90E68D7CD0C24EC39B90BDD26B86C702725EE8C116AF67AC)
) expected(Name,DefinitionHash)
LEFT JOIN sys.sql_modules m ON m.object_id=OBJECT_ID(expected.Name)
WHERE ISNULL(HASHBYTES('SHA2_256',TRIM(CHAR(10) FROM REPLACE(CASE WHEN LEFT(m.definition,6)='ALTER '
    THEN STUFF(m.definition,1,5,'CREATE') ELSE m.definition END,CHAR(13),''))),0x)<>expected.DefinitionHash
 OR m.uses_ansi_nulls<>1 OR m.uses_quoted_identifier<>1 OR m.execute_as_principal_id IS NOT NULL)
 THROW 56539,'Workflow module definition differs.',1;
IF EXISTS(SELECT 1 FROM sys.database_permissions WHERE major_id=OBJECT_ID('clauth.CheckConfirmedTransferAuthority')
 AND permission_name='EXECUTE' AND grantee_principal_id IN (0,USER_ID('cl9a_counseling_runtime'),USER_ID('cl9a_erp_runtime')))
 THROW 56539,'Direct execution of the authority bridge is forbidden.',1;

:r .\VerifyLegacyAuthority.sql
