IF @state NOT IN ('Baseline','Applied')
 OR (SELECT COUNT(*) FROM clauth.SchemaMigration)<>CASE WHEN @state='Applied' THEN 9 ELSE 8 END
 OR (@state='Applied' AND NOT EXISTS (SELECT 1 FROM clauth.SchemaMigration
       WHERE VersionKey=@r1bVersion AND ScriptSha256=@r1bReceipt))
 OR (@state='Baseline' AND EXISTS (SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey=@r1bVersion))
    THROW 56222,'R1B receipt or state differs.',1;

DECLARE @evidenceId int=OBJECT_ID(N'clauth.AppointmentScopeEvidence',N'U');
DECLARE @columns table(Name sysname,TypeName sysname,MaxLength smallint,Scale tinyint);
INSERT @columns VALUES ('HistoricalCounselingDepartment','varchar',10,0),('OwnershipEstablishedUtc','datetime2',7,3),
 ('OwnershipResponsibilityId','bigint',8,0),('OwnershipSource','varchar',20,0);
IF @evidenceId IS NULL
 OR (@state='Applied' AND (
      EXISTS (SELECT c.Name,c.TypeName,c.MaxLength,c.Scale FROM @columns c EXCEPT
              SELECT c.name,TYPE_NAME(c.user_type_id),c.max_length,c.scale
              FROM sys.columns c WHERE c.object_id=@evidenceId AND c.is_nullable=1)
      OR NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=@evidenceId
          AND name='FK_CLHistoricalOwnership_Responsibility' AND is_disabled=0 AND is_not_trusted=0
          AND referenced_object_id=OBJECT_ID(N'clauth.ResponsibilityPeriod',N'U'))
      OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=@evidenceId
          AND name='CK_CLHistoricalOwnership_Evidence' AND is_disabled=0 AND is_not_trusted=0)
      OR NOT EXISTS(SELECT 1 FROM sys.triggers WHERE parent_id=@evidenceId
          AND name='TR_AppointmentScopeEvidence_HistoricalOwnership' AND is_disabled=0)))
 OR (@state='Baseline' AND EXISTS(SELECT 1 FROM sys.columns c JOIN @columns e ON e.Name=c.name
                                 WHERE c.object_id=@evidenceId))
 THROW 56222,'R1B evidence schema differs.',1;

DECLARE @actual table(ModuleName sysname PRIMARY KEY,DefinitionSha256 binary(32) NULL,SettingsMatch bit NULL);
INSERT @actual
SELECT e.ModuleName,HASHBYTES('SHA2_256',
 CASE WHEN CHARINDEX(N'ALTER PROCEDURE ',x.Body)>0 AND
           (CHARINDEX(N'CREATE PROCEDURE ',x.Body)=0 OR CHARINDEX(N'ALTER PROCEDURE ',x.Body)<CHARINDEX(N'CREATE PROCEDURE ',x.Body))
      THEN STUFF(x.Body,CHARINDEX(N'ALTER PROCEDURE ',x.Body),5,N'CREATE') ELSE x.Body END),
 CASE WHEN m.uses_ansi_nulls=1 AND m.uses_quoted_identifier=1 THEN 1 ELSE 0 END
FROM @expected e
LEFT JOIN sys.sql_modules m ON m.object_id=OBJECT_ID(e.ModuleName)
CROSS APPLY (VALUES(REPLACE(m.definition,CHAR(13),''))) x(Body);
IF EXISTS(SELECT 1 FROM @expected e JOIN @actual a ON a.ModuleName=e.ModuleName
    CROSS APPLY (VALUES(CASE WHEN @state='Applied' THEN e.Applied ELSE e.Baseline END)) x(Hash)
    WHERE (x.Hash IS NULL AND OBJECT_ID(e.ModuleName) IS NOT NULL)
       OR (x.Hash IS NOT NULL AND (a.DefinitionSha256 IS NULL OR a.DefinitionSha256<>x.Hash OR a.SettingsMatch<>1)))
 THROW 56222,'Unexpected R1B module definition or settings.',1;
