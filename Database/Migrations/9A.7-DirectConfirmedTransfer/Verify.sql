:ON ERROR EXIT
:r .\Variables.sql
:r .\Guard.sql
:r .\VerifyState.sql
SELECT VersionKey,ScriptSha256 FROM clauth.SchemaMigration
    WHERE VersionKey IN ('010-r4b-confirmed-transfer-authority','011-r4b-confirmed-transfer-workflow',
        '012-rev11-direct-confirmed-transfer') ORDER BY VersionKey;
