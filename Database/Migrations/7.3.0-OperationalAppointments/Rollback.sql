SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @lock<0 THROW 56438,'Operational scope lock unavailable.',1;
IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration
    WHERE VersionKey='005-operational-appointments' AND ScriptSha256=__HASH__)
    THROW 56438,'Operational appointment receipt differs.',1;
IF EXISTS(SELECT 1 FROM clauth.AppointmentOwnerEvent WITH(UPDLOCK,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM clauth.AppointmentScopeEvidence WITH(UPDLOCK,HOLDLOCK))
    THROW 56438,'Evidence-preserving operational rollback refused.',1;
DROP TABLE clauth.AppointmentOwnerEvent;
DROP TABLE clauth.AppointmentScopeEvidence;
DELETE clauth.SchemaMigration WHERE VersionKey='005-operational-appointments';
COMMIT;
