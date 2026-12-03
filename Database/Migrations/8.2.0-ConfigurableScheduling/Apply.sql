SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @lock<0 THROW 56440,'Schedule migration lock unavailable.',1;

IF EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='007-configurable-scheduling')
BEGIN
    IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration
        WHERE VersionKey='007-configurable-scheduling' AND ScriptSha256=__HASH__)
        THROW 56440,'Schedule migration receipt differs.',1;
    COMMIT;
    SELECT 'configurable scheduling already applied';
    RETURN;
END;
IF (SELECT COUNT(*) FROM clauth.SchemaMigration)<>6
   OR NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='006-clinical-case-responsibility'
       AND ScriptSha256=0x544F3192A5C0426F59D23317A8A272F20566491F5AE30D0C8E3ECB84818713B4)
   OR ISNULL(HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCL_ValidateBooking')),CHAR(13),'')),0x)
      <>0xB49A196C8B08AAD6B3631B0B14F67A3F18AA44B325107D487F2BCDAF01F7F044
   OR ISNULL(HASHBYTES('SHA2_256',REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.spCounselorAvailability_Select')),CHAR(13),'')),0x)
      <>0x1D22D6E69A166E76794CA83741AE4F36D048AE2709CF339E420F15D34C2D5144
    THROW 56440,'Schedule migration predecessor differs.',1;
IF EXISTS(SELECT 1 FROM sys.crypt_properties WHERE class=1 AND major_id IN
    (OBJECT_ID('dbo.spCL_ValidateBooking'),OBJECT_ID('dbo.spCounselorAvailability_Select')))
    THROW 56440,'Schedule predecessor has signatures to preserve.',1;

__SCHEMA__

INSERT clauth.SchedulePredecessor
SELECT name,OBJECT_DEFINITION(OBJECT_ID(name)),HASHBYTES('SHA2_256',OBJECT_DEFINITION(OBJECT_ID(name)))
FROM (VALUES('dbo.spCL_ValidateBooking'),('dbo.spCounselorAvailability_Select')) modules(name);

__MODULES__

INSERT clauth.SchemaMigration(VersionKey,ScriptSha256,AppliedUtc)
    VALUES('007-configurable-scheduling',__HASH__,SYSUTCDATETIME());
COMMIT;
SELECT 'configurable scheduling applied';
