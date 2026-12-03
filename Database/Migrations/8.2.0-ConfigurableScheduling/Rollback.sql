SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @lock<0 THROW 56440,'Schedule migration lock unavailable.',1;
IF NOT EXISTS(SELECT 1 FROM clauth.SchemaMigration
    WHERE VersionKey='007-configurable-scheduling' AND ScriptSha256=__HASH__)
    THROW 56440,'Schedule migration receipt differs.',1;
IF EXISTS(SELECT 1 FROM clauth.ScheduleRevision)
   OR EXISTS(SELECT 1 FROM clauth.DirectorPreview WHERE Operation IN ('publish_schedule','withdraw_schedule'))
   OR EXISTS(SELECT 1 FROM clauth.DirectorAuditEvent WHERE Operation IN ('publish_schedule','withdraw_schedule'))
   OR EXISTS(SELECT 1 FROM clauth.PermissionGrant WHERE Capability IN ('director_schedule_read','director_schedule_write'))
    THROW 56441,'Schedule rollback would discard or invalidate scheduling evidence.',1;
IF (SELECT COUNT(*) FROM clauth.SchedulePredecessor)<>2 OR EXISTS (
    SELECT 1 FROM clauth.SchedulePredecessor WHERE ModuleName NOT IN
        ('dbo.spCL_ValidateBooking','dbo.spCounselorAvailability_Select')
       OR HASHBYTES('SHA2_256',Definition)<>DefinitionHash
) THROW 56440,'Saved schedule predecessor differs.',1;

DECLARE @original nvarchar(max),@name sysname,@id int,@temporary sysname;
DECLARE originals CURSOR LOCAL FAST_FORWARD FOR SELECT ModuleName,Definition FROM clauth.SchedulePredecessor;
OPEN originals;
FETCH NEXT FROM originals INTO @name,@original;
WHILE @@FETCH_STATUS=0
BEGIN
    IF CHARINDEX('ALTER PROCEDURE '+@name,@original)>0
        EXEC sys.sp_executesql @original;
    ELSE IF CHARINDEX('CREATE PROCEDURE '+@name,@original)>0
    BEGIN
        SET @id=OBJECT_ID(@name,'P');
        IF @id IS NULL OR EXISTS(SELECT 1 FROM sys.database_permissions WHERE class=1 AND major_id=@id)
           OR EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=1 AND major_id=@id)
           OR EXISTS(SELECT 1 FROM sys.crypt_properties WHERE class=1 AND major_id=@id)
           OR EXISTS(SELECT 1 FROM sys.sql_expression_dependencies WHERE referenced_id=@id AND is_schema_bound_reference=1)
           OR EXISTS(SELECT 1 FROM sys.objects WHERE object_id=@id AND principal_id IS NOT NULL)
            THROW 56440,'The schedule procedure has protected object metadata.',1;
        SET @temporary=N'Phase82Rollback_'+OBJECT_NAME(@id);
        IF OBJECT_ID(N'dbo.'+@temporary) IS NOT NULL THROW 56440,'Rollback object name occupied.',1;
        EXEC sys.sp_rename @name,@temporary,'OBJECT';
        EXEC sys.sp_executesql @original;
        DECLARE @drop nvarchar(185)=N'DROP PROCEDURE dbo.'+QUOTENAME(@temporary);
        EXEC sys.sp_executesql @drop;
    END
    ELSE THROW 56440,'Expected schedule definition header missing.',1;
    FETCH NEXT FROM originals INTO @name,@original;
END;
CLOSE originals;
DEALLOCATE originals;

DROP PROCEDURE clauth.ChangeSchedule;
DROP FUNCTION clauth.ScheduleReservations,clauth.ScheduleCoverage,clauth.SchedulePublishedRanges,
    clauth.SchedulePublicationAt,clauth.ScheduleOfficeAllows;
DROP TABLE clauth.SchedulePredecessor,clauth.SchedulePublicationRange,clauth.SchedulePublication,
    clauth.ScheduleRevision,clauth.ScheduleOfficeHours,clauth.ScheduleTemplateRange,clauth.ScheduleTemplate;
DELETE clauth.SchemaMigration WHERE VersionKey='007-configurable-scheduling';
COMMIT;
SELECT 'configurable scheduling rolled back';
