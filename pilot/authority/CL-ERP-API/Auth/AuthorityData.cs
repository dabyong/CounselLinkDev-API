using System.Data;
using System.Diagnostics;
using System.Reflection;
using CounselLink.Erp.Data;
using Dapper;
using CounselLink.Erp.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CounselLink.Erp.Auth;

internal sealed class ProtocolStore(DbContextOptions<ProtocolStore> options, IConfiguration configuration) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema("auth");
        if (configuration["HostedSynthetic:SimpleLogin"] != "true")
            model.UseOpenIddict();
    }
}

internal sealed record Account(Guid AccountId, string Alias, string? StudentId, string? EmployeeId,
    string State, int Generation, string? PasswordHash);
internal sealed record Session(Guid SessionId, Guid AccountId, DateTime DeadlineUtc, string Alias,
    string? StudentId, string? EmployeeId);
internal sealed record Grant(Guid SessionId, string Audience, string ClientId, string AuthorizationId, bool Issued);

internal sealed class AuthorityData(ProtocolStore protocol, IConfiguration configuration)
{
    internal const string Target = "CounselLinkDev";
    internal const string Guard = """
        SET NOCOUNT ON;
        IF DB_NAME()<>'CounselLinkDev'
         OR ISNULL(CONVERT(varchar(32),SERVERPROPERTY('ProductVersion')),'')<>'15.0.4510.2'
         OR ISNULL(CONVERT(int,SERVERPROPERTY('EngineEdition')),0)<>4
         OR ISNULL(CONVERT(sysname,SERVERPROPERTY('InstanceName')),'')<>'CLSTAGING'
         OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),'')<>'Shared memory'
         OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('auth_scheme')),'') NOT IN ('NTLM','KERBEROS','NEGOTIATE')
         OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLinkERP.SyntheticStaging'
            AND CONVERT(varchar(36),value)='f9d8f52b-11a6-4afc-94f8-930e79d03119')
         OR NOT EXISTS (SELECT 1 FROM sys.databases WHERE database_id=DB_ID()
            AND compatibility_level=150 AND collation_name='SQL_Latin1_General_CP1_CI_AS'
            AND snapshot_isolation_state=0 AND is_read_committed_snapshot_on=0
            AND is_trustworthy_on=0 AND is_db_chaining_on=0)
         OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.RuntimeBoundary'
            AND CONVERT(varchar(16),value)='9A.1B')
         OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.CombinedSynthetic' AND CONVERT(varchar(36),value)='e4475aa9-0ccc-42e4-b319-960cf3ee86fd')
         THROW 56001,'Phase 5B disposable database guard refused.',1;
        """;
    internal static string Connection => new SqlConnectionStringBuilder
    {
        DataSource = @"lpc:.\CLSTAGING",
        InitialCatalog = Target,
        IntegratedSecurity = true,
        Encrypt = SqlConnectionEncryptOption.Optional,
        Pooling = false,
        Enlist = false,
        ConnectRetryCount = 0,
        ConnectTimeout = 5
    }.ConnectionString;

    internal static void RequireRuntime()
    {
        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT_X64");
        if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Isolated runtime is required.");
        foreach (var (assembly, framework) in new[]
        {
            (typeof(object).Assembly, "Microsoft.NETCore.App"),
            (typeof(PasswordHasher<object>).Assembly, "Microsoft.AspNetCore.App")
        })
        {
            var expected = Path.GetFullPath(Path.Combine(root, "shared", framework, "10.0.15"));
            if (!string.Equals(Path.GetDirectoryName(assembly.Location), expected, StringComparison.OrdinalIgnoreCase)
              || FileVersionInfo.GetVersionInfo(assembly.Location).ProductVersion?.StartsWith("10.0.15", StringComparison.Ordinal) != true)
                throw new InvalidOperationException("Serviced runtime identity refused.");
        }
    }

    private IDbConnection Db => protocol.Database.GetDbConnection();
    private IDbTransaction Tx => protocol.Database.CurrentTransaction!.GetDbTransaction();
    internal Task<int> Execute(string sql, object? args = null) => Db.ExecuteAsync(sql, args, Tx, 10);
    internal Task<T?> One<T>(string sql, object? args = null) => Db.QuerySingleOrDefaultAsync<T>(sql, args, Tx, 10);
    internal Task<IEnumerable<T>> Many<T>(string sql, object? args = null) => Db.QueryAsync<T>(sql, args, Tx, 10);

    internal async Task<IDbContextTransaction> Begin()
    {
        await protocol.Database.OpenConnectionAsync();
        if (RestrictedRuntime.Enabled(configuration))
            await RestrictedRuntime.VerifySql(Db, erp: true);
        else if (HostedStage.Enabled(configuration))
            await HostedStage.VerifySql(Db, configuration);
        else
            await Db.ExecuteAsync(new CommandDefinition(Guard, commandTimeout: 5));
        var tx = await protocol.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            await Execute("""
                DECLARE @status int;
                EXEC @status=sys.sp_getapplock @Resource='CounselLinkERP.Phase5B.Authority',
                   @LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=8000;
                IF @status<0 THROW 56180,'Authority temporarily unavailable.',1;
                """);
            return tx;
        }
        catch
        {
            await tx.DisposeAsync();
            throw;
        }
    }

    internal async Task VerifyStartup(bool operatorMode, bool syntheticPasswords, SyntheticFixture fixture)
    {
        await using var tx = await Begin();
        var role = operatorMode ? "cl9a_erp_security_operator" : "cl9a_erp_runtime";
        var other = operatorMode ? "cl9a_erp_runtime" : "cl9a_erp_security_operator";
        if (!HostedStage.Enabled(configuration))
            await Execute("""
            IF ISNULL(IS_MEMBER(@role),0)<>1 OR ISNULL(IS_MEMBER(@other),0)<>0
              OR ISNULL(IS_MEMBER('db_owner'),0)<>0 OR ISNULL(IS_SRVROLEMEMBER('sysadmin'),0)<>0
              OR ISNULL(IS_MEMBER('db_accessadmin'),0)<>0
              OR ISNULL(IS_MEMBER('db_securityadmin'),0)<>0 OR ISNULL(IS_MEMBER('db_ddladmin'),0)<>0
              OR ISNULL(IS_MEMBER('db_datareader'),0)<>0 OR ISNULL(IS_MEMBER('db_datawriter'),0)<>0
              OR ISNULL(IS_MEMBER('cl9a_counseling_runtime'),0)<>0
              OR ISNULL(IS_MEMBER('cl9a_erp_migration'),0)<>0
              OR ISNULL(IS_MEMBER('cl9a_migration'),0)<>0 OR ISNULL(IS_MEMBER('cl9a_maintenance'),0)<>0
              OR (@operatorMode=0 AND (ISNULL(IS_MEMBER('cl9a_security_operator'),0)<>0 OR
                  ISNULL(HAS_PERMS_BY_NAME('dbo.Appointment','OBJECT','SELECT'),0)<>0 OR
                  ISNULL(HAS_PERMS_BY_NAME('clauth.OpenStudentIntake','OBJECT','EXECUTE'),0)<>0 OR
                  HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','ALTER ANY USER')=1 OR
                  HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE PROCEDURE')=1))
                THROW 56482,'ERP process role refused.',1;
            """,new { role,other,operatorMode });
        await Execute("""
            IF NOT EXISTS (SELECT 1 FROM sys.sql_modules WHERE object_id=OBJECT_ID('ops.GetFixtureDigest','P')
                AND HASHBYTES('SHA2_256',REPLACE(definition,CHAR(13),''))=
                0xD85E6EA4D3132AD45744B13BD8B3BA1AFA289485EE078DCECF1275A5A71B9EA0)
              THROW 56001,'Digest procedure guard refused.',1;
            DECLARE @digest binary(32),@rows bigint;
            EXEC ops.GetFixtureDigest @digest OUTPUT,@rows OUTPUT;
            IF @rows<>@FixtureRows OR @digest IS NULL OR @digest<>CONVERT(binary(32),@FixtureDigest,2)
             OR (SELECT COUNT(*) FROM ops.SeedManifest)<>@ManifestVersion
             OR NOT EXISTS (SELECT 1 FROM ops.SeedManifest WHERE ManifestKey='GUIDANCE_DEMO' AND ManifestVersion=@ManifestVersion AND DataSha256=@digest)
             OR (@ManifestVersion=2 AND NOT EXISTS (SELECT 1 FROM ops.SeedManifest
                WHERE ManifestKey='GUIDANCE_DEMO' AND ManifestVersion=1
                AND DataSha256=0xCC143A6FD8A730EAEDAC80DFA037618E2C6A51AA9817C9600829176B510931F5))
             OR EXISTS (SELECT a.AccountId FROM auth.Account a LEFT JOIN auth.Credential c ON c.AccountId=a.AccountId
               WHERE (a.State='ACTIVE' AND c.AccountId IS NULL)
                  OR (@syntheticPasswords=0 AND a.State='PENDING' AND c.AccountId IS NOT NULL))
             OR (@syntheticPasswords=0 AND (SELECT COUNT(*) FROM auth.Account) NOT IN (0,32))
             OR (@syntheticPasswords=1 AND @operatorMode=0 AND EXISTS(
                SELECT 1 FROM [identity].UserAccount u
                WHERE u.AccountStatus='UNPROVISIONED'
                  AND NOT EXISTS (SELECT 1 FROM auth.Account a WHERE a.AccountId=u.AccountId)))
             OR EXISTS (SELECT 1 FROM auth.SessionGrant g LEFT JOIN auth.OpenIddictAuthorizations a ON a.Id=g.AuthorizationId
               WHERE a.Id IS NULL)
              THROW 56001,'Phase 5B fixture or runtime integrity refused.',1;
            """, new { operatorMode, syntheticPasswords, fixture.FixtureRows, FixtureDigest = fixture.Digest, fixture.ManifestVersion });
        var versions = (await Db.QueryAsync<string>("""
            SELECT VersionKey+'|'+CONVERT(char(64),ScriptSha256,2) FROM ops.SchemaMigration ORDER BY VersionKey
            """, transaction: Tx)).ToArray();
        var reviewed = Resource("versions.txt");
        if (string.Join('\n', versions) != reviewed.Trim())
            throw new InvalidOperationException("Phase 5B migration inventory refused.");
        var catalog = (await Db.QueryAsync<string>(Resource("catalog.sql"), transaction: Tx)).ToArray();
        var expectedCatalog = Resource("runtime-catalog.txt").TrimEnd().Split('\n');
        var mismatch = Array.FindIndex(expectedCatalog, line =>
            !catalog.Contains(line, StringComparer.Ordinal));
        if (catalog.Length != expectedCatalog.Length ||
            !catalog.Select(line => line.TrimEnd(' ')).SequenceEqual(expectedCatalog, StringComparer.Ordinal))
            throw new InvalidOperationException($"Phase 5B catalog inventory refused ({catalog.Length}/{expectedCatalog.Length}, row {mismatch}).");
        await tx.CommitAsync();
    }

    private static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Phase5B.{name}")
            ?? throw new InvalidOperationException("Phase 5B catalog evidence is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    internal Task<Account?> GetAccount(string alias) => One<Account>("""
        SELECT a.*,c.PasswordHash FROM auth.Account a JOIN [identity].UserAccount u ON u.AccountID=a.AccountId
        LEFT JOIN auth.Credential c ON c.AccountId=a.AccountId
        WHERE a.Alias=@alias AND u.AccountStatus='UNPROVISIONED'
        """, new { alias });

    internal Task<Session?> GetSession(Guid id) => One<Session>("""
        SELECT s.SessionId,s.AccountId,s.DeadlineUtc,a.Alias,a.StudentId,a.EmployeeId
        FROM auth.Session s JOIN auth.Account a ON a.AccountId=s.AccountId
        JOIN [identity].UserAccount u ON u.AccountID=a.AccountId
        WHERE s.SessionId=@id AND s.RevokedUtc IS NULL AND s.Generation=a.Generation
          AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED' AND s.DeadlineUtc>SYSUTCDATETIME()
          AND DATEADD(minute,30,s.LastActiveUtc)>SYSUTCDATETIME()
        """, new { id });

    internal Task<Session?> GetLiveAccess(string tokenId, string audience) => One<Session>("""
            SELECT s.SessionId,s.AccountId,s.DeadlineUtc,a.Alias,a.StudentId,a.EmployeeId
            FROM auth.OpenIddictTokens t JOIN auth.OpenIddictAuthorizations az ON az.Id=t.AuthorizationId
            JOIN auth.SessionGrant g ON g.AuthorizationId=az.Id JOIN auth.Session s ON s.SessionId=g.SessionId
            JOIN auth.Account a ON a.AccountId=s.AccountId JOIN [identity].UserAccount u ON u.AccountID=a.AccountId
            WHERE t.Id=@tokenId AND t.Type='urn:ietf:params:oauth:token-type:access_token' AND t.Status='valid' AND az.Status='valid'
              AND g.Audience=@audience AND g.Issued=1 AND s.RevokedUtc IS NULL AND s.Generation=a.Generation
              AND a.State='ACTIVE' AND u.AccountStatus='UNPROVISIONED'
              AND s.DeadlineUtc>SYSUTCDATETIME() AND DATEADD(minute,30,s.LastActiveUtc)>SYSUTCDATETIME()
            """, new { tokenId, audience });

    internal Task<Grant?> GetGrant(Guid id, string audience) => One<Grant>("""
        SELECT * FROM auth.SessionGrant WHERE SessionId=@id AND Audience=@audience
        """, new { id, audience });

    internal Task<int> Revoke(Guid id) => Execute("EXEC auth.RevokeAuthoritySession @id=@id;", new { id });

    internal async Task PropagateReuse(Guid correlation)
    {
        var sessions = await Db.QueryAsync<Guid>("""
            SELECT DISTINCT s.SessionId FROM auth.Session s JOIN auth.SessionGrant g ON g.SessionId=s.SessionId
            JOIN auth.OpenIddictAuthorizations az ON az.Id=g.AuthorizationId
            WHERE az.Status='revoked' AND s.RevokedUtc IS NULL
            """, transaction: Tx);
        foreach (var session in sessions)
        {
            await Revoke(session);
            await Audit("refresh_reuse", correlation, session: session);
        }
    }

    internal Task<int> Audit(string code, Guid correlation, Guid? account = null, Guid? session = null) => Execute("EXEC auth.AppendAuthorityAudit @code=@code,@account=@account,@session=@session,@correlation=@correlation;", new { code, correlation, account, session });
}
