-- One sorted inventory for exact catalog and module comparisons.
WITH inventory AS (
    SELECT CONCAT('SCHEMA|',name,'|',USER_NAME(principal_id)) AS entry
    FROM sys.schemas WHERE name IN ('academic','directory','identity','ops','auth')
    UNION ALL
    SELECT CONCAT('OBJECT|',SCHEMA_NAME(o.schema_id),'.',o.name,'|',o.type,'|',
        COALESCE(OBJECT_SCHEMA_NAME(o.parent_object_id)+'.'+OBJECT_NAME(o.parent_object_id),'-'))
    FROM sys.objects o WHERE o.is_ms_shipped=0 AND SCHEMA_NAME(o.schema_id) IN ('academic','directory','identity','ops','auth')
    UNION ALL
    SELECT CONCAT('COLUMN|',SCHEMA_NAME(t.schema_id),'.',t.name,'|',c.column_id,'|',c.name,'|',
        TYPE_NAME(c.user_type_id),'|',c.max_length,'|',c.precision,'|',c.scale,'|',c.is_nullable,'|',
        COALESCE(c.collation_name,'-'),'|',c.is_identity,'|',
        COALESCE(CONVERT(varchar(30),ic.seed_value),'-'),'|',COALESCE(CONVERT(varchar(30),ic.increment_value),'-'))
    FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
    LEFT JOIN sys.identity_columns ic ON c.object_id=ic.object_id AND c.column_id=ic.column_id
    WHERE t.is_ms_shipped=0 AND SCHEMA_NAME(t.schema_id) IN ('academic','directory','identity','ops','auth')
    UNION ALL
    SELECT CONCAT('CHECK|',SCHEMA_NAME(c.schema_id),'.',c.name,'|',c.is_disabled,'|',c.is_not_trusted,'|',c.definition)
    FROM sys.check_constraints c WHERE SCHEMA_NAME(c.schema_id) IN ('academic','directory','identity','ops','auth')
    UNION ALL
    SELECT CONCAT('DEFAULT|',SCHEMA_NAME(d.schema_id),'.',d.name,'|',
        COL_NAME(d.parent_object_id,d.parent_column_id),'|',d.definition) FROM sys.default_constraints d WHERE SCHEMA_NAME(d.schema_id) IN ('academic','directory','identity','ops','auth')
    UNION ALL
    SELECT CONCAT('FOREIGN|',SCHEMA_NAME(f.schema_id),'.',f.name,'|',c.constraint_column_id,'|',
        COL_NAME(c.parent_object_id,c.parent_column_id),'|',OBJECT_SCHEMA_NAME(c.referenced_object_id),'.',
        OBJECT_NAME(c.referenced_object_id),'|',COL_NAME(c.referenced_object_id,c.referenced_column_id),'|',
        f.delete_referential_action,'|',f.update_referential_action,'|',f.is_disabled,'|',f.is_not_trusted)
    FROM sys.foreign_keys f JOIN sys.foreign_key_columns c ON c.constraint_object_id=f.object_id WHERE SCHEMA_NAME(f.schema_id) IN ('academic','directory','identity','ops','auth')
    UNION ALL
    SELECT CONCAT('INDEX|',SCHEMA_NAME(t.schema_id),'.',t.name,'|',i.name,'|',i.type,'|',i.is_unique,'|',
        i.is_primary_key,'|',i.is_unique_constraint,'|',i.is_disabled,'|',
        REPLACE(REPLACE(COALESCE(i.filter_definition,'-'),CHAR(13),''),CHAR(10),' '))
    FROM sys.tables t JOIN sys.indexes i ON i.object_id=t.object_id AND i.index_id>0 WHERE t.is_ms_shipped=0 AND SCHEMA_NAME(t.schema_id) IN ('academic','directory','identity','ops','auth')
    UNION ALL
    SELECT CONCAT('INDEXCOLUMN|',SCHEMA_NAME(t.schema_id),'.',t.name,'|',i.name,'|',c.index_column_id,'|',
        c.key_ordinal,'|',COL_NAME(t.object_id,c.column_id),'|',c.is_descending_key,'|',c.is_included_column)
    FROM sys.tables t JOIN sys.indexes i ON i.object_id=t.object_id AND i.index_id>0
    JOIN sys.index_columns c ON i.object_id=c.object_id AND i.index_id=c.index_id WHERE t.is_ms_shipped=0 AND SCHEMA_NAME(t.schema_id) IN ('academic','directory','identity','ops','auth')
    UNION ALL
    SELECT CONCAT('MODULE|',SCHEMA_NAME(o.schema_id),'.',o.name,'|',
        CONVERT(char(64),HASHBYTES('SHA2_256',REPLACE(m.definition,CHAR(13),'')),2),'|',
        m.uses_ansi_nulls,'|',m.uses_quoted_identifier,'|',COALESCE(CONVERT(char(1),tr.is_disabled),'-'))
    FROM sys.objects o JOIN sys.sql_modules m ON o.object_id=m.object_id
    LEFT JOIN sys.triggers tr ON o.object_id=tr.object_id WHERE o.is_ms_shipped=0 AND SCHEMA_NAME(o.schema_id) IN ('academic','directory','identity','ops','auth')
    UNION ALL
    SELECT DISTINCT CONCAT('DEPENDENCY|',SCHEMA_NAME(o.schema_id),'.',o.name,'|',
        COALESCE(d.referenced_server_name,'-'),'|',COALESCE(d.referenced_database_name,'-'),'|',
        COALESCE(d.referenced_schema_name,'-'),'|',d.referenced_entity_name,'|',d.is_caller_dependent)
    FROM sys.sql_modules m JOIN sys.objects o ON o.object_id=m.object_id
    CROSS APPLY sys.dm_sql_referenced_entities(QUOTENAME(SCHEMA_NAME(o.schema_id))+'.'+QUOTENAME(o.name),'OBJECT') d
    WHERE o.is_ms_shipped=0 AND SCHEMA_NAME(o.schema_id) IN ('academic','directory','identity','ops','auth')
      -- The entity-scoped function repeats some trigger parent bindings with no schema.
      AND NOT (o.type='TR' AND d.referenced_schema_name IS NULL
        AND d.referenced_database_name IS NULL AND d.referenced_server_name IS NULL
        AND d.referenced_entity_name=OBJECT_NAME(o.parent_object_id))
    UNION ALL
    SELECT CONCAT('DEPENDENCY|',SCHEMA_NAME(c.schema_id),'.',c.name,'|-|-|',
        OBJECT_SCHEMA_NAME(c.parent_object_id),'|',OBJECT_NAME(c.parent_object_id),'|0')
    FROM sys.check_constraints c
    WHERE SCHEMA_NAME(c.schema_id) IN ('academic','directory','identity','ops','auth')
    UNION ALL
    SELECT DISTINCT CONCAT('DEPENDENCY|',SCHEMA_NAME(t.schema_id),'.',t.name,'|-|-|',
        SCHEMA_NAME(t.schema_id),'|',t.name,'|0')
    FROM sys.tables t JOIN sys.indexes i ON i.object_id=t.object_id
    WHERE t.is_ms_shipped=0 AND i.has_filter=1
      AND SCHEMA_NAME(t.schema_id) IN ('academic','directory','identity','ops','auth')
)
SELECT CONVERT(nvarchar(4000),REPLACE(REPLACE(entry COLLATE Latin1_General_100_BIN2,CHAR(13),''),CHAR(10),' ')) AS catalog_entry
FROM inventory ORDER BY catalog_entry OPTION (MAXDOP 1, MAX_GRANT_PERCENT = 1);
