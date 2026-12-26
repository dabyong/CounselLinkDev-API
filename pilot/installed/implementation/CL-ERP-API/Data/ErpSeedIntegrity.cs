namespace CounselLink.Erp.Data;

internal static class ErpSeedIntegrity
{
    // Both startup paths validate the same approved fixture while retaining their own catalog checks.
    internal const string Verify = """
        IF NOT EXISTS (
            SELECT 1 FROM sys.sql_modules WHERE object_id=OBJECT_ID('ops.GetFixtureDigest','P')
              AND HASHBYTES('SHA2_256',REPLACE(definition,CHAR(13),''))=
                  0xD85E6EA4D3132AD45744B13BD8B3BA1AFA289485EE078DCECF1275A5A71B9EA0
        )
            THROW 56001,'ERP fixture digest module refused.',1;

        DECLARE @observedFixture binary(32), @fixtureRows bigint;
        EXEC ops.GetFixtureDigest @observedFixture OUTPUT, @fixtureRows OUTPUT;
        IF @Academic2026=1
        BEGIN
            IF @fixtureRows<>647 OR @observedFixture IS NULL OR
               @observedFixture<>0x95EB2B2A261CCD9A2CD50884929DD532AA2FB6EC9E42A26040801EA3D70CE927
               OR (SELECT COUNT_BIG(*) FROM ops.SeedManifest)<>2
               OR NOT EXISTS (
                   SELECT 1 FROM ops.SeedManifest original
                   JOIN ops.SeedManifest calendar ON calendar.AppliedAtUtc>original.AppliedAtUtc
                   WHERE CONVERT(varbinary(40),original.ManifestKey)=CONVERT(varbinary(40),'GUIDANCE_DEMO')
                     AND original.ManifestVersion=1
                     AND original.ManifestSha256=0x187813765324E0A198F8D0EDC18AC6449C5B7F28DD62701A6BBD2F79DF45F977
                     AND original.DataSha256=0xCC143A6FD8A730EAEDAC80DFA037618E2C6A51AA9817C9600829176B510931F5
                     AND CONVERT(varbinary(40),calendar.ManifestKey)=CONVERT(varbinary(40),'GUIDANCE_DEMO')
                     AND calendar.ManifestVersion=2
                     AND calendar.ManifestSha256=0x2FAD3A3BF877E0D64AC698C4DA5180C561E5A3549D35368506E7FFE7C7AA1427
                     AND calendar.DataSha256=@observedFixture
               )
                THROW 56001,'Academic2026 ERP seed manifest or digest refused.',1;
        END
        ELSE IF @fixtureRows<>430 OR @observedFixture IS NULL OR
                @observedFixture<>CONVERT(binary(32),@ExpectedOriginalDigest,2)
                OR (SELECT COUNT_BIG(*) FROM ops.SeedManifest)<>1
                OR NOT EXISTS (
                    SELECT 1 FROM ops.SeedManifest WHERE ManifestKey='GUIDANCE_DEMO'
                      AND ManifestVersion=1 AND DataSha256=@observedFixture
                )
            THROW 56001,'Original ERP seed manifest or digest refused.',1;
        """;
}
