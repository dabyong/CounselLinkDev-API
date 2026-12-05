:ON ERROR EXIT
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
:r .\Target.sql
IF @@TRANCOUNT<>0 THROW 56200,'R1A requires its own transaction.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource='CounselLink.Director.EffectiveScope',
    @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
IF @lock<0 THROW 56200,'Effective scope lock unavailable for R1A.',1;

DECLARE @version varchar(80)='008-r1a-clinical-completion-integrity',
        @objectId int=OBJECT_ID(N'clauth.CompleteClinicalAppointmentForEffectiveScope',N'P'),
        @old binary(32)=0xC18AE9375D1251EA5530D995A6C76A01C48BB90D5B77575AE07B7523D142C170,
        @new binary(32)=0x6C64297522F41F564CABEDAD37A0B1AC781E77F2671B4E13FCA0AF95E438D30D;
DECLARE @definition nvarchar(max)=REPLACE(OBJECT_DEFINITION(@objectId),CHAR(13),'');
IF LEFT(@definition,16)=N'ALTER PROCEDURE ' SET @definition=STUFF(@definition,1,5,N'CREATE');
DECLARE @current binary(32)=HASHBYTES('SHA2_256',@definition);
IF @current IS NULL OR @current NOT IN (@old,@new) OR NOT EXISTS (
    SELECT 1 FROM sys.sql_modules WHERE object_id=@objectId AND uses_ansi_nulls=1 AND uses_quoted_identifier=1)
    THROW 56201,'Unexpected effective-scope completion definition or module settings.',1;


IF EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey=@version AND ScriptSha256<>@new)
 OR (@current=@new AND NOT EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey=@version))
 OR (@current=@old AND EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey=@version))
    THROW 56202,'R1A migration receipt and definition disagree.',1;

DECLARE @direction varchar(12)='$(Direction)';
IF @direction NOT IN ('Apply','Rollback') THROW 56200,'Invalid R1A migration direction.',1;
IF (@direction='Apply' AND @current=@new) OR (@direction='Rollback' AND @current=@old)
BEGIN
    COMMIT;
    SELECT @direction AS Direction,'Already in requested state' AS Result;
    RETURN;
END;

DECLARE @update nvarchar(250)=N'            UPDATE dbo.Appointment SET AppointmentStatusID=3, AttendanceStatusID=2',
        @timing nvarchar(2600)=N'            DECLARE @NowPh datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME());
            IF @SessionDate>CONVERT(date,@NowPh) OR @SessionStartTime>@NowPh OR @SessionEndTime>@NowPh
                THROW 53506, ''Actual clinical session time is in the future.'', 1;

            IF EXISTS (SELECT 1 FROM dbo.Appointment a
                       WHERE a.AppointmentID=@AppointmentID AND ISNULL(a.AppointmentTypeID,0)<>2
                         AND DATEADD(second,DATEDIFF(second,CONVERT(time(0),''00:00''),
                                     COALESCE(a.StartTime,a.AppointmentTime)),
                                     CONVERT(datetime2(0),a.AppointmentDate))>@NowPh)
                THROW 53507, ''Scheduled clinical appointment has not started.'', 1;

            UPDATE dbo.Appointment SET AppointmentStatusID=3, AttendanceStatusID=2',
        @clock nvarchar(150)=N'            DECLARE @NowPh datetime2(7)=DATEADD(hour,8,SYSUTCDATETIME());'+NCHAR(10),
        @cleanup nvarchar(150)=N'            EXEC dbo.spCL_CloseInactiveV2 @AppointmentID,@NowPh;';
SET @timing=REPLACE(@timing,CHAR(13),'');
IF @direction='Apply'
BEGIN
    SET @definition=REPLACE(@definition,@clock,N'');
    SET @definition=REPLACE(@definition,@update,@timing);
END
ELSE
BEGIN
    SET @definition=REPLACE(@definition,@timing,@update);
    SET @definition=REPLACE(@definition,@cleanup,@clock+@cleanup);
END;
DECLARE @expected binary(32)=CASE WHEN @direction='Apply' THEN @new ELSE @old END;
IF HASHBYTES('SHA2_256',@definition)<>@expected
    THROW 56203,'R1A transformed procedure differs from the reviewed fingerprint.',1;
SET @definition=STUFF(@definition,1,6,N'ALTER');
EXEC sys.sp_executesql @definition;
SET @definition=REPLACE(OBJECT_DEFINITION(@objectId),CHAR(13),'');
IF LEFT(@definition,16)=N'ALTER PROCEDURE ' SET @definition=STUFF(@definition,1,5,N'CREATE');
IF ISNULL(HASHBYTES('SHA2_256',@definition),0x)<>@expected
    THROW 56203,'R1A installed procedure differs from the reviewed fingerprint.',1;
IF @direction='Apply'
    INSERT clauth.SchemaMigration
    VALUES(@version,@new,SYSUTCDATETIME());
ELSE
    DELETE clauth.SchemaMigration WHERE VersionKey=@version AND ScriptSha256=@new;
COMMIT;
SELECT @direction AS Direction,CONVERT(varchar(64),@expected,2) AS CanonicalDefinitionSha256;
