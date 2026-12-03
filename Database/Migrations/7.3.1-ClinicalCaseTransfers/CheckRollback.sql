SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @status int;
EXEC @status=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @status<0 THROW 56438,'Effective scope unavailable.',1;
IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='006-clinical-case-responsibility' AND ScriptSha256=__HASH__)
    THROW 56438,'Clinical case migration receipt differs.',1;
IF EXISTS(SELECT 1 FROM clauth.CaseResponsibility WITH(UPDLOCK,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM clauth.ManagedFollowUpResponsibility WITH(UPDLOCK,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM clauth.ClinicalHandoff WITH(UPDLOCK,HOLDLOCK))
 OR EXISTS(SELECT 1 FROM clauth.CaseTransferEvent WITH(UPDLOCK,HOLDLOCK))
    THROW 56438,'Rollback refused to preserve clinical responsibility and handoff evidence.',1;
ROLLBACK;
