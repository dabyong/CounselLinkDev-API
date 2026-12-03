"""Build a combined synthetic database on the approved offline SQL instance."""
from hashlib import sha256
from pathlib import Path
import re
import sys
from zipfile import ZipFile

sys.dont_write_bytecode = True
SCRIPT = Path(__file__).resolve()
LOCAL = next(path for path in SCRIPT.parents if (path / "Offline-Staging").is_dir())
HERE = LOCAL / "SingleDatabase"
sys.path.insert(0, str(LOCAL / "Offline-Staging"))
import Package as accepted

f = accepted.f
TARGET = "CounselLinkDev"
SCRATCH = "CounselLinkDev_ConsolidationRestore"
MARKER = "e4475aa9-0ccc-42e4-b319-960cf3ee86fd"
MARKER_NAME = "CounselLink.CombinedSynthetic"
OWNER = "cl_erp_schema_owner"
ERP_SCHEMAS = ("academic", "auth", "directory", "identity", "ops")
CL_SCHEMAS = ("clauth", "dbo")
BASE_HASH = "3603A05B9E81EB240237B812A8A715065B32C706C644DB0C668ED39E02C631D3"
SOURCE_ARCHIVE_HASH = "4680A44D1EE87DD45D13194DD8DC09AC399D0F32ECBA920725F7A8DDDA2174CB"
ORIGINAL_DIGEST_MODULE_HASH = "98E08AE39431D8CB7B2213EB776CEAA72E4DEF8896DDE50A1F29714CA23CB8D2"
BACKUP_HASHES = (
    "547875CB017EC58004BC0D55893AD0F66938B2CED9222AD1B65DA36B5852144B",
    "83CC503C5D96ABE4C3040CAEC3AC822A62E052F49C884FF30E33A7858CE45989",
)
ERP_ROLES = {"cl9a_security_operator": "cl9a_erp_security_operator",
             "cl9a_migration": "cl9a_erp_migration"}


def check(test, message):
    if not test:
        raise RuntimeError(message)


def literal(value):
    return "N'" + str(value).replace("'", "''") + "'"


def ident(value):
    return "[" + value.replace("]", "]]") + "]"


def run(db, body):
    check(db in (TARGET, SCRATCH, "master", *f.names), "Unapproved database name")
    return f.raw_sql(f.engine + """
IF ISNULL(IS_SRVROLEMEMBER('sysadmin'),0)<>1
 THROW 56484,'Offline package operator missing.',1;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
GO
""" + body, database=db)


def guard(db, merged=True):
    check(db in (TARGET, SCRATCH), "Invalid combined target")
    marker = f"""
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0
  AND name={literal(MARKER_NAME)} AND CONVERT(varchar(36),value)={literal(MARKER)})
""" if merged else ""
    return f"""
IF DB_NAME()<>{literal(db)}
 OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID()
    AND compatibility_level=150 AND collation_name='SQL_Latin1_General_CP1_CI_AS'
    AND is_trustworthy_on=0 AND is_db_chaining_on=0
    AND snapshot_isolation_state=0 AND is_read_committed_snapshot_on=0)
 OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0
    AND name='CounselLink.SyntheticStaging'
    AND CONVERT(varchar(36),value)='058bc56c-9362-4bb0-8881-80063647dc7a')
 {marker}
 THROW 56484,'Combined target refused.',1;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
"""


def side_catalog():
    query = accepted.catalog.replace("\r\n", "\n")
    predicate = "SCHEMA_NAME({}.schema_id) IN ('academic','directory','identity','ops','auth')"
    for alias in ("o", "t"):
        query = query.replace(f"{alias}.is_ms_shipped=0",
                              f"{alias}.is_ms_shipped=0 AND {predicate.format(alias)}")
    query, count = re.subn(r"FROM sys\.objects o WHERE is_ms_shipped=0",
                           "FROM sys.objects o WHERE o.is_ms_shipped=0 AND " + predicate.format("o"), query)
    check(count == 1, "Unqualified object inventory changed")
    for table, alias in (("check_constraints", "c"), ("default_constraints", "d"), ("foreign_keys", "f")):
        pattern = rf"(FROM sys\.{table} {alias}[^\n]*)"
        query, count = re.subn(pattern, rf"\1 WHERE {predicate.format(alias)}", query)
        check(count == 1, "Catalog source shape changed")
    return query


def table_names(catalog):
    return [row.split("|")[1] for row in catalog if row.startswith("OBJECT|") and row.split("|")[2].strip() == "U"]


def compare(actual, wanted, label):
    missing = set(wanted) - set(actual)
    extra = set(actual) - set(wanted)
    check(sorted(actual) == sorted(wanted),
          f"{label}: {len(actual)}/{len(wanted)}, missing={sorted(missing)[:5]}, extra={sorted(extra)[:5]}")


def rows(db, tables):
    sql = []
    for table in tables:
        qualified = ".".join(map(ident, table.split(".")))
        sql.append(f"""
SELECT CONVERT(char(64),HASHBYTES('SHA2_256',
 (SELECT r.* FOR JSON PATH,INCLUDE_NULL_VALUES,WITHOUT_ARRAY_WRAPPER)),2) AS digest
INTO #row_digest FROM {qualified} AS r;
DECLARE @serialized varchar(max)=(SELECT digest AS [text()] FROM #row_digest
 ORDER BY digest COLLATE Latin1_General_100_BIN2 FOR XML PATH(''),TYPE).value('.','varchar(max)');
SELECT CONCAT({literal(table)},'|',COUNT_BIG(*),'|',
 CONVERT(char(64),HASHBYTES('SHA2_256',COALESCE(@serialized,'')),2)) FROM #row_digest;
DROP TABLE #row_digest;
""")
    return run(db, "\nGO\n".join(sql)).splitlines()


def identities(db):
    return run(db, """
SELECT CONCAT(OBJECT_SCHEMA_NAME(i.object_id),'.',OBJECT_NAME(i.object_id),'|',i.name,'|',
              COALESCE(CONVERT(varchar(42),i.last_value),'-'))
FROM sys.identity_columns i JOIN sys.tables t ON t.object_id=i.object_id WHERE t.is_ms_shipped=0;
""").splitlines()


def permissions(db):
    return run(db, """
SELECT CONCAT(g.name COLLATE DATABASE_DEFAULT,'|',p.permission_name COLLATE DATABASE_DEFAULT,'|',
  CASE p.class WHEN 0 THEN 'DATABASE'
   WHEN 1 THEN CONCAT('OBJECT::',OBJECT_SCHEMA_NAME(p.major_id),'.',OBJECT_NAME(p.major_id))
   WHEN 3 THEN CONCAT('SCHEMA::',SCHEMA_NAME(p.major_id))
   ELSE CONCAT('UNEXPECTED:',p.class_desc COLLATE DATABASE_DEFAULT) END COLLATE DATABASE_DEFAULT,'|',
  CASE WHEN p.class=1 AND p.minor_id>0 THEN COL_NAME(p.major_id,p.minor_id) ELSE '' END COLLATE DATABASE_DEFAULT,
  '|',p.state COLLATE DATABASE_DEFAULT)
FROM sys.database_permissions p JOIN sys.database_principals g ON g.principal_id=p.grantee_principal_id
WHERE g.name LIKE 'cl9a[_]%';
IF EXISTS(SELECT 1 FROM sys.database_role_members r JOIN sys.database_principals g
 ON g.principal_id=r.role_principal_id WHERE g.name LIKE 'cl9a[_]%')
 THROW 56484,'Package role membership is populated.',1;
""").splitlines()


def reviewed_grants(side):
    return sorted("|".join(row) for row in accepted.reference_grants(side))


def mapped_grants():
    result = set(reviewed_grants(1))
    for row in reviewed_grants(0):
        role, right, target, column, state = row.split("|")
        role = ERP_ROLES.get(role, role)
        if right == "VIEW DEFINITION" and target == "DATABASE":
            for schema in ERP_SCHEMAS:
                result.add(f"{role}|{right}|SCHEMA::{schema}|{column}|{state}")
        else:
            result.add(f"{role}|{right}|{target}|{column}|{state}")
    return sorted(result)


def fixture_digest_definition():
    base = f.root / "Database/ERP/migrations/001-initial.sql"
    check(f.digest(base.read_bytes()) == BASE_HASH, "Base ERP migration checksum differs")
    sql = base.read_text(encoding="utf-8")
    start = sql.index("CREATE PROCEDURE ops.GetFixtureDigest")
    original = "\n" + sql[start:].rsplit("GO",1)[0]
    check(f.digest(original.encode("utf-16-le")) == ORIGINAL_DIGEST_MODULE_HASH,
          "Original fixture digest definition differs")
    catalog = [row.split("|") for row in accepted.expected[0]]
    keys = {row[1]: row[2] for row in catalog if row[0] == "INDEX" and row[5] == "1"}
    inserts = []
    for table in fixture_tables():
        index = keys[table]
        ordered = sorted((int(row[4]),row[5]) for row in catalog
                         if row[:3] == ["INDEXCOLUMN",table,index] and int(row[4]) > 0)
        check(bool(ordered), "Fixture table has no reviewed primary key")
        order = ", ".join(ident(name) for _, name in ordered)
        qualified = ".".join(map(ident, table.split(".")))
        inserts.append(f"    INSERT @fixture VALUES ({literal(table)},\n"
                       f"        (SELECT COUNT_BIG(*) FROM {qualified}),\n"
                       f"        (SELECT * FROM {qualified} ORDER BY {order} FOR JSON PATH, INCLUDE_NULL_VALUES));")
    # SQL Server 2019 stores CREATE OR ALTER with the two intervening keywords removed.
    return """CREATE   PROCEDURE ops.GetFixtureDigest @Digest binary(32) OUTPUT, @Rows bigint OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @fixture table (
        TableName nvarchar(128) COLLATE Latin1_General_100_CI_AS NOT NULL PRIMARY KEY,
        FixtureRows bigint NOT NULL,
        Payload nvarchar(max) NULL
    );
""" + "\n".join(inserts) + """
    SELECT @Rows = SUM(FixtureRows) FROM @fixture;
    DECLARE @serialized nvarchar(max) = (
        SELECT CONCAT(TableName, ':',
            CONVERT(char(64), HASHBYTES('SHA2_256', COALESCE(Payload, N'[]')), 2), ';') AS [text()]
        FROM @fixture
        ORDER BY TableName
        FOR XML PATH(''), TYPE
    ).value('.', 'nvarchar(max)');
    SET @Digest = HASHBYTES('SHA2_256', @serialized);
END;
"""


def fixture_tables():
    return sorted(table for table in table_names(accepted.expected[0])
                  if table.split(".")[0] in ("academic", "directory", "identity"))


def fixture_digest_module_hash():
    return f.digest(fixture_digest_definition().encode("utf-16-le"))


def expected_catalog(mapped_digest=True):
    erp = [row.rsplit("|", 1)[0] + "|" + OWNER if row.startswith("SCHEMA|") else row
           for row in accepted.expected[0]]
    if mapped_digest:
        erp = [row.replace(ORIGINAL_DIGEST_MODULE_HASH, fixture_digest_module_hash())
               if row.startswith("MODULE|ops.GetFixtureDigest|") else row for row in erp]
        erp.extend(f"DEPENDENCY|ops.GetFixtureDigest|-|-|{schema}|{name}|0"
                   for schema, name in (table.split(".") for table in fixture_tables()))
    return erp, accepted.expected[1]


def preflight():
    for i, db in enumerate(f.names):
        backup = accepted.backup_dir / (db + ".bak")
        check(f.digest(backup.read_bytes()) == BACKUP_HASHES[i], "Staging backup checksum differs")
        f.sql(i, "IF NOT EXISTS(" + accepted.sql_marker.replace("SELECT COUNT(*)", "SELECT 1").rstrip().rstrip(";")
              + ") THROW 56484,'Staging boundary marker missing.',1;")
        compare(f.sql(i, accepted.queries[i]).splitlines(), accepted.expected[i], db + " catalog")
        compare(permissions(db), reviewed_grants(i), db + " permissions")
    check(set(ERP_SCHEMAS).isdisjoint(CL_SCHEMAS), "Schema collision")
    for catalog in accepted.expected:
        for line in catalog:
            fields = line.split("|")
            if fields[0] == "DEPENDENCY":
                check(fields[2:4] == ["-", "-"], "Database or server dependency: " + line)
    accepted.verify_fixtures()
    print("PASS two original catalogs, grants, backup hashes and ERP fixture", flush=True)


def restore_new(db, backup):
    files = run("master", f"RESTORE FILELISTONLY FROM DISK={literal(backup)};").splitlines()
    check(len(files) == 2, "Backup requires an unexpected file layout")
    logical = {row.split("|")[2]: row.split("|")[0] for row in files}
    check(logical.keys() == {"D", "L"}, "Backup file types differ")
    run("master", f"""
IF DB_NAME()<>'master' OR DB_ID({literal(db)}) IS NOT NULL
 THROW 56484,'Restore target already occupied.',1;
RESTORE VERIFYONLY FROM DISK={literal(backup)} WITH CHECKSUM;
DECLARE @data nvarchar(4000)=CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultDataPath'))+
 {literal(db + '.mdf')};
DECLARE @log nvarchar(4000)=CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultLogPath'))+
 {literal(db + '_log.ldf')};
RESTORE DATABASE {ident(db)} FROM DISK={literal(backup)} WITH CHECKSUM,RECOVERY,
 MOVE {literal(logical['D'])} TO @data,MOVE {literal(logical['L'])} TO @log;
""")


def build_ddl():
    base = f.root / "Database/ERP/migrations/001-initial.sql"
    check(f.digest(base.read_bytes()) == BASE_HASH, "Base ERP migration checksum differs")
    # Column declarations are one per line in the reviewed ERP migration inputs.
    # Keep any explicitly declared collations and pin names inherited from ERP's old database.
    pattern = (r"(?im)^([ \t]+(?:\[\w+\]|\w+)[ \t]+"
               r"\[?(?:n?varchar|n?char)\]?[ \t]*\([ \t]*(?:\d+|max)[ \t]*\))(?![ \t]+COLLATE\b)")
    paths = ("002-auth-state", "003-openiddict-store", "004-privileged-auth")
    versions = dict(line.split("|") for line in f.read(f.auth_root+"versions.txt").splitlines())
    pieces = [base.read_bytes().decode("utf-8-sig")]
    for version in paths:
        path = f.auth_root + version + ".sql"
        check(f.digest(f.files[path]) == versions[version], "ERP migration checksum differs: " + version)
        body = f.read(path)
        if version == paths[-1]:
            body = body[body.index("CREATE TABLE auth.PasskeyEnrollment"):body.index("INSERT ops.SchemaMigration")]
        pieces.append(body)
    statements = []
    for body in pieces:
        for batch in re.split(r"(?im)^GO[ \t]*\r?$", re.sub(pattern, r"\1 COLLATE Latin1_General_100_CI_AS", body)):
            if not batch.strip():
                continue
            # Replay procedures and triggers from exact stored definitions below.
            if re.match(r"(?is)\s*(create (procedure|trigger)|declare @writers)", batch):
                continue
            statements.append(batch.strip())
    return statements


def exact_modules():
    entries = run(f.names[0], """
SELECT CONCAT(o.object_id,'|',s.name,'.',o.name,'|',m.uses_ansi_nulls,'|',m.uses_quoted_identifier,'|',
 COALESCE(CONVERT(varchar(1),tr.is_disabled),'-'),'|',COALESCE(CONVERT(varchar(30),m.execute_as_principal_id),'-'))
FROM sys.sql_modules m JOIN sys.objects o ON o.object_id=m.object_id
 JOIN sys.schemas s ON s.schema_id=o.schema_id LEFT JOIN sys.triggers tr ON tr.object_id=o.object_id
WHERE o.is_ms_shipped=0 ORDER BY CASE o.type WHEN 'TR' THEN 2 ELSE 1 END,s.name,o.name;
""")
    chunks = run(f.names[0], """
WITH positions AS (
 SELECT TOP (100) ROW_NUMBER() OVER (ORDER BY object_id) AS n FROM sys.all_objects
)
SELECT CONCAT(o.object_id,'|',
 CONVERT(varchar(6000),SUBSTRING(CONVERT(varbinary(max),m.definition),(p.n-1)*3000+1,3000),2))
FROM sys.sql_modules m JOIN sys.objects o ON o.object_id=m.object_id
 JOIN positions p ON (p.n-1)*3000<DATALENGTH(m.definition)
WHERE o.is_ms_shipped=0
ORDER BY o.object_id,p.n;
""")
    payloads = {}
    for row in chunks.splitlines():
        object_id, payload = row.split("|")
        payloads.setdefault(object_id, []).append(payload)
    commands = []
    for row in entries.splitlines():
        object_id, name, ansi, quoted, disabled, context = row.split("|")
        check(object_id.isdigit() and ansi == quoted == "1" and disabled in ("-", "0")
              and context == "-", "Unexpected ERP module attributes: " + name)
        definition = bytes.fromhex("".join(payloads[object_id])).decode("utf-16-le")
        # The runtime definitions are stored as CREATE OR ALTER or CREATE.
        check(re.match(r"(?is)(?:\s|--[^\n]*\n)*CREATE\s+(?:OR\s+ALTER\s+)?(?:PROC(?:EDURE)?|TRIGGER)\s", definition) is not None,
              "Unexpected ERP module kind: " + name)
        commands.append(definition)
    return commands


def erp_copy(tables):
    source = ident(f.names[0])
    identity_state = {line.split("|")[0]: line.split("|")[2] for line in identities(f.names[0])}
    column_rows = run(f.names[0], """
SELECT CONCAT(OBJECT_SCHEMA_NAME(t.object_id),'.',t.name,'|',
 CONVERT(nvarchar(3500),STRING_AGG(CONVERT(nvarchar(max),QUOTENAME(c.name)),',')
 WITHIN GROUP(ORDER BY c.column_id)))
FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
WHERE t.is_ms_shipped=0 AND c.is_computed=0 AND c.system_type_id<>189 AND c.generated_always_type=0
GROUP BY t.object_id,t.name;
""")
    by_table = dict(line.split("|",1) for line in column_rows.splitlines())
    check(set(by_table) == set(tables), "ERP column inventory differs")
    statements = []
    for table in tables:
        two_part = ".".join(map(ident,table.split(".")))
        columns = by_table[table]
        check(columns.startswith("[") and columns.endswith("]"), "Bad column list for " + table)
        data = f"INSERT {two_part} ({columns}) SELECT {columns} FROM {source}.{two_part};"
        if table in identity_state:
            data = f"SET IDENTITY_INSERT {two_part} ON;\n{data}\nSET IDENTITY_INSERT {two_part} OFF;"
            last = identity_state[table]
            if last != "-":
                check(re.fullmatch(r"-?\d+",last), "Unexpected identity value")
                data += f"\nDBCC CHECKIDENT ({literal(two_part)}, RESEED, {last}) WITH NO_INFOMSGS;"
        statements.append(data)
    return statements


def dynamic(body):
    return "EXEC sys.sp_executesql " + literal(body) + ";"


def create(resume=False):
    preflight()
    tables = table_names(accepted.expected[0])
    check(len(tables) == 41, f"Unexpected ERP table count {len(tables)}")
    ddl, modules, copy = build_ddl(), exact_modules(), erp_copy(tables)
    original = [module for module in modules if
                f.digest(module.replace("\r","").encode("utf-16-le")) == ORIGINAL_DIGEST_MODULE_HASH]
    check(len(original) == 1, "Original digest module was not uniquely identified")
    modules[modules.index(original[0])] = fixture_digest_definition()
    if not resume:
        restore_new(TARGET, accepted.backup_dir / (f.names[1] + ".bak"))
    compare(run(TARGET, accepted.queries[1]).splitlines(), accepted.expected[1], "Counseling base")
    compare(rows(TARGET, table_names(accepted.expected[1])),
            rows(f.names[1], table_names(accepted.expected[1])), "Counseling staging data")
    body = [guard(TARGET, merged=False), f"""
IF EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name={literal(MARKER_NAME)})
 OR EXISTS (SELECT 1 FROM sys.schemas WHERE name IN ('academic','directory','identity','ops','auth'))
 OR EXISTS (SELECT 1 FROM sys.dm_exec_sessions WHERE is_user_process=1
     AND database_id=DB_ID() AND session_id<>@@SPID)
 OR EXISTS (SELECT 1 FROM sys.database_files WHERE physical_name NOT LIKE
     '%'+CHAR(92)+'CounselLinkDev.mdf' AND physical_name NOT LIKE '%'+CHAR(92)+'CounselLinkDev[_]log.ldf')
 THROW 56484,'Consolidation requires the pristine, separately restored counseling base.',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
"""]
    body.extend(dynamic(batch) for batch in ddl)
    body.extend(f"ALTER TABLE {'.'.join(map(ident,t.split('.')))} NOCHECK CONSTRAINT ALL;" for t in tables)
    body.extend(copy)
    body.extend(f"ALTER TABLE {'.'.join(map(ident,t.split('.')))} WITH CHECK CHECK CONSTRAINT ALL;" for t in tables)
    body.extend(dynamic(module) for module in modules)
    body.extend((f"CREATE USER {ident(OWNER)} WITHOUT LOGIN;",
                 f"CREATE ROLE cl9a_erp_runtime AUTHORIZATION dbo;",
                 "CREATE ROLE cl9a_erp_security_operator AUTHORIZATION dbo;",
                 "CREATE ROLE cl9a_erp_migration AUTHORIZATION dbo;"))
    body.extend(f"ALTER AUTHORIZATION ON SCHEMA::{ident(name)} TO {ident(OWNER)};" for name in ERP_SCHEMAS)
    for row in set(mapped_grants()) - set(reviewed_grants(1)):
        role, right, object_name, column, state = row.split("|")
        check(state == "G", "Unexpected grant state")
        clause = ""
        if object_name.startswith("OBJECT::"):
            clause = " ON OBJECT::" + ".".join(map(ident, object_name[8:].split(".")))
            if column:
                clause += " (" + ident(column) + ")"
        elif object_name.startswith("SCHEMA::"):
            clause = " ON SCHEMA::" + ident(object_name[8:])
        else:
            check(object_name == "DATABASE" and not column, "Unexpected securable type")
        body.append(f"GRANT {right}{clause} TO {ident(role)};")
    body.extend((
        "EXEC ops.ValidateIntegrity;",
        f"EXEC sys.sp_addextendedproperty @name={literal(f.props[0])},@value={literal(f.markers[0])};",
        f"EXEC sys.sp_addextendedproperty @name={literal(MARKER_NAME)},@value={literal(MARKER)};",
        "COMMIT;",
    ))
    run(TARGET, "\n".join(body))
    verify(TARGET)


def verify(db, mapped_digest=True, check_integrity=True):
    if check_integrity:
        run(db, guard(db) + "\nDBCC CHECKDB WITH NO_INFOMSGS,MAXDOP=1;")
    erp_catalog, cl_catalog = expected_catalog(mapped_digest)
    all_schemas = accepted.queries[1].replace("'dbo','clauth'","'dbo','clauth','academic','directory','identity','ops','auth'")
    compare(run(db, all_schemas).splitlines(), erp_catalog + cl_catalog, db + " combined catalog")
    compare(run(db, side_catalog()).splitlines(), erp_catalog, db + " scoped ERP catalog")
    compare(permissions(db), mapped_grants(), db + " combined permissions")
    if mapped_digest:
        context = run(db, """
SELECT CONCAT(IIF(m.execute_as_principal_id IS NULL,'CALLER','UNEXPECTED'),'|',USER_NAME(s.principal_id))
FROM sys.sql_modules m JOIN sys.objects o ON o.object_id=m.object_id
JOIN sys.schemas s ON s.schema_id=o.schema_id
WHERE m.object_id=OBJECT_ID('ops.GetFixtureDigest','P') AND o.principal_id IS NULL;
""")
        check(context == f"CALLER|{OWNER}", "Digest execution authority differs")
    all_rows = []
    for i, catalog in enumerate(accepted.expected):
        names = table_names(catalog)
        observed = rows(db, names)
        compare(observed, rows(f.names[i], names), db + " data")
        all_rows.extend(observed)
    compare(identities(db), identities(f.names[0]) + identities(f.names[1]), db + " identity state")
    result = run(db, """
DECLARE @digest binary(32),@rows bigint;
EXEC ops.GetFixtureDigest @digest OUTPUT,@rows OUTPUT;
SELECT CONCAT(@rows,'|',CONVERT(char(64),@digest,2));
""")
    check(result == "430|CC143A6FD8A730EAEDAC80DFA037618E2C6A51AA9817C9600829176B510931F5",
          "Combined ERP fixture digest differs")
    integrity = "CHECKDB, " if check_integrity else ""
    print(f"PASS {db}: {integrity}{len(erp_catalog)} ERP and {len(cl_catalog)} counseling catalog rows, "
          f"{len(mapped_grants())} grants, {len(all_rows)} table digests and identities, approved 430-row ERP fixture",
          flush=True)


def complete_digest_boundary():
    verify(TARGET, mapped_digest=False, check_integrity=False)
    run(TARGET, guard(TARGET) + f"""
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF NOT EXISTS(SELECT 1 FROM sys.sql_modules WHERE object_id=OBJECT_ID('ops.GetFixtureDigest','P')
 AND execute_as_principal_id IS NULL
 AND HASHBYTES('SHA2_256',REPLACE(definition,CHAR(13),''))=0x{ORIGINAL_DIGEST_MODULE_HASH})
 THROW 56484,'Unreviewed digest module predecessor.',1;
{dynamic(fixture_digest_definition().replace("CREATE   PROCEDURE", "CREATE OR ALTER PROCEDURE", 1))}
DECLARE @digest binary(32),@rows bigint;
EXEC ops.GetFixtureDigest @digest OUTPUT,@rows OUTPUT;
IF @rows<>430 OR @digest IS NULL
 OR @digest<>0xCC143A6FD8A730EAEDAC80DFA037618E2C6A51AA9817C9600829176B510931F5
 THROW 56484,'Static digest did not preserve the approved fixture.',1;
COMMIT;
""")
    verify(TARGET, check_integrity=False)


def package():
    accepted.verify_fixtures()
    verify(TARGET)
    final = HERE / "CounselLinkDev.bak"
    check(not final.exists(), "Combined backup already exists")
    run("master", f"IF DB_ID({literal(SCRATCH)}) IS NOT NULL THROW 56484,'Restore probe occupied.',1;")
    run(TARGET, guard(TARGET) + f"""
IF EXISTS(SELECT 1 FROM sys.dm_exec_sessions WHERE is_user_process=1 AND database_id=DB_ID() AND session_id<>@@SPID)
 THROW 56484,'Quiesce combined candidate first.',1;
BACKUP DATABASE {ident(TARGET)} TO DISK={literal(final)} WITH COPY_ONLY,CHECKSUM;
""")
    restore_new(SCRATCH, final)
    print(f"PASS native COPY_ONLY/CHECKSUM backup, VERIFYONLY and restore into {SCRATCH}", flush=True)
    verify(SCRATCH)
    print(f"SHA256 {f.digest(final.read_bytes())}  {final.stat().st_size} bytes  {final.name}", flush=True)


if __name__ == "__main__":
    modes = {"preflight": preflight, "create": create, "resume": lambda: create(resume=True),
             "package": package, "verify": lambda: verify(TARGET), "complete-digest-boundary": complete_digest_boundary}
    if len(sys.argv) != 2 or sys.argv[1] not in modes:
        raise SystemExit("Choose preflight, create, resume, verify, complete-digest-boundary, or package.")
    modes[sys.argv[1]]()
