using Dapper;
using CounselLink.Erp.Hosting;
using Microsoft.Data.SqlClient;

namespace CounselLink.Erp.Data;

public sealed class ErpDatabase(SyntheticFixture fixture, IConfiguration? configuration = null)
{
    private const string VerifyTarget = """
        IF DB_NAME() <> @Database
           OR ISNULL(CONVERT(int, SERVERPROPERTY('EngineEdition')), 0) <> 4
           OR ISNULL(CONVERT(varchar(32), SERVERPROPERTY('ProductVersion')), '') <> '15.0.4510.2'
           OR ISNULL(CONVERT(sysname, SERVERPROPERTY('InstanceName')), '') <> 'CLSTAGING'
           OR ISNULL(CONVERT(nvarchar(40), CONNECTIONPROPERTY('net_transport')), '') <> 'Shared memory'
           OR ISNULL(CONVERT(nvarchar(40), CONNECTIONPROPERTY('auth_scheme')), '') NOT IN ('NTLM','KERBEROS','NEGOTIATE')
           OR NOT EXISTS (
               SELECT 1 FROM sys.extended_properties WHERE class = 0 AND name = @MarkerName
               AND CONVERT(varchar(36), value) = @MarkerValue
           )
           OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.CombinedSynthetic' AND CONVERT(varchar(36),value)='e4475aa9-0ccc-42e4-b319-960cf3ee86fd')
           OR NOT EXISTS (
               SELECT 1 FROM sys.databases WHERE database_id = DB_ID() AND compatibility_level = 150
               AND collation_name = 'SQL_Latin1_General_CP1_CI_AS' AND snapshot_isolation_state = 0
               AND is_read_committed_snapshot_on = 0
           )
            THROW 56001, 'Synthetic ERP target guard refused.', 1;
        """;

    private const string VerifyData = """
        IF NOT EXISTS (
            SELECT 1 FROM sys.sql_modules
            WHERE object_id = OBJECT_ID(N'ops.GetFixtureDigest', N'P')
              AND HASHBYTES('SHA2_256', REPLACE(definition, CHAR(13), '')) =
                  0xD85E6EA4D3132AD45744B13BD8B3BA1AFA289485EE078DCECF1275A5A71B9EA0
        )
            THROW 56001, 'Synthetic ERP digest module guard refused.', 1;

        DECLARE @observed binary(32), @rows bigint;
        EXEC ops.GetFixtureDigest @observed OUTPUT, @rows OUTPUT;
        IF @rows <> @FixtureRows OR @observed IS NULL OR @observed <> CONVERT(binary(32), @Digest, 2)
           OR (SELECT COUNT(*) FROM ops.SchemaMigration) <> 4
           OR NOT EXISTS (SELECT 1 FROM ops.SchemaMigration WHERE VersionKey = '001-initial'
            AND ScriptSha256 = 0x3603A05B9E81EB240237B812A8A715065B32C706C644DB0C668ED39E02C631D3)
           OR (SELECT COUNT(*) FROM ops.SeedManifest) <> @ManifestVersion
           OR NOT EXISTS (SELECT 1 FROM ops.SeedManifest WHERE ManifestKey = 'GUIDANCE_DEMO'
            AND ManifestVersion = @ManifestVersion AND DataSha256 = @observed)
           OR (@ManifestVersion=2 AND NOT EXISTS (SELECT 1 FROM ops.SeedManifest
            WHERE ManifestKey='GUIDANCE_DEMO' AND ManifestVersion=1
            AND DataSha256=0xCC143A6FD8A730EAEDAC80DFA037618E2C6A51AA9817C9600829176B510931F5))
            THROW 56001, 'Synthetic ERP fixture guard refused.', 1;
        """;

    private readonly bool hosted = configuration is not null && HostedStage.Enabled(configuration);
    private readonly string connectionString = configuration is not null && RestrictedRuntime.Enabled(configuration)
        ? RestrictedRuntime.Connection(configuration, erp: true, enlist: false)
        : configuration is not null && HostedStage.Enabled(configuration)
            ? HostedStage.Connection(configuration, enlist: false) : new SqlConnectionStringBuilder
    {
        DataSource = @"lpc:.\CLSTAGING",
        InitialCatalog = fixture.Database,
        IntegratedSecurity = true,
        ApplicationIntent = ApplicationIntent.ReadOnly,
        ApplicationName = "CounselLink ERP Synthetic API",
        Encrypt = SqlConnectionEncryptOption.Optional,
        Pooling = false,
        Enlist = false,
        ConnectRetryCount = 0,
        ConnectTimeout = 5
    }.ConnectionString;

    public async Task VerifyFixtureAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(VerifyData,
                new { fixture.Digest, fixture.FixtureRows, fixture.ManifestVersion },
                cancellationToken: cancellationToken));
        }
        catch (SqlException exception)
        {
            throw new InvalidOperationException($"The approved synthetic ERP fixture could not be verified (SQL {exception.Number}).");
        }
    }

    public async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            if (configuration is not null && RestrictedRuntime.Enabled(configuration))
                await RestrictedRuntime.VerifySql(connection, erp: true, cancellationToken);
            else if (hosted)
                await HostedStage.VerifySql(connection, configuration!);
            else
                await connection.ExecuteAsync(new CommandDefinition(VerifyTarget,
                    new { fixture.Database, fixture.MarkerName, fixture.MarkerValue }, cancellationToken: cancellationToken));
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    internal async Task<List<T>> QueryAsync<T>(string sql, object? parameters, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        return (await connection.QueryAsync<T>(new CommandDefinition(sql, parameters, cancellationToken: ct))).AsList();
    }

    internal static DbString Identifier(string value, int length) => new()
    {
        Value = value, IsAnsi = true, Length = length
    };
}
