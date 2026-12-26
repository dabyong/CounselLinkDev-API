using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using CounselLink.API.Authorization;
using CounselLink.API.Data;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

const string host = "localhost:9443";
var day = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
var actor = new CounselingActor(Guid.NewGuid(), Guid.NewGuid(), "EMP0307", false);
var authority = new TestAuthority(actor, day);
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Phase5D:Endpoint"] = "https://" + host,
    ["Phase73A:OperationsEnabled"] = "true",
    ["R4BRestricted:Enabled"] = "true",
    ["DirectorPhase2:VerificationEnabled"] = "true"
}).Build();

var express = args.SequenceEqual(new[] { "--sql-express" });
if (args.Length != 0 && !express)
    throw new ArgumentException("Expected only --sql-express or no arguments.");
var machine = Environment.MachineName;
var migration = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
    "../../../../../Database/Migrations/9A.11-DirectorDashboardService"));
var binding = new SqlConnectionStringBuilder
{
    DataSource = express ? $@"lpc:{machine}\SQLEXPRESS" : @"(localdb)\CounselLinkDashboardAuth",
    InitialCatalog = "master",
    IntegratedSecurity = true,
    Encrypt = SqlConnectionEncryptOption.Optional,
    Pooling = false
};
await using var master = new SqlConnection(binding.ConnectionString);
await master.OpenAsync();
var allowedServer = await master.ExecuteScalarAsync<int>("""
    SELECT CASE WHEN CONVERT(int,SERVERPROPERTY('ProductMajorVersion'))=15 AND
        ((@Express=0 AND CONVERT(int,SERVERPROPERTY('IsLocalDB'))=1) OR
         (@Express=1 AND CONVERT(int,SERVERPROPERTY('EngineEdition'))=4
           AND CONVERT(sysname,SERVERPROPERTY('InstanceName'))='SQLEXPRESS'
           AND CONNECTIONPROPERTY('net_transport')='Shared memory')) THEN 1 ELSE 0 END;
    """, new { Express = express });
if (allowedServer != 1)
    throw new InvalidOperationException("Expected the dedicated local SQL Server 2019 test instance.");

var database = "DirectorDashboardAuth_" + Guid.NewGuid().ToString("N");
await master.ExecuteAsync($"CREATE DATABASE [{database}];");
try
{
    await master.ExecuteAsync($"ALTER DATABASE [{database}] SET COMPATIBILITY_LEVEL=150;");
    binding.InitialCatalog = database;
    await using var fixture = new SqlConnection(binding.ConnectionString);
    await fixture.OpenAsync();
    await fixture.ExecuteAsync("CREATE SCHEMA directory;");
    await fixture.ExecuteAsync("CREATE SCHEMA clauth;");
    await fixture.ExecuteAsync("""
        CREATE TABLE directory.Office (OfficeID int PRIMARY KEY, OfficeCode varchar(12) UNIQUE, IsActive bit);
        CREATE TABLE directory.EmployeeServicePeriod (
            EmployeeID varchar(7), OfficeID int, EmploymentStatus varchar(12),
            EffectiveFrom date, EffectiveTo date NULL);
        CREATE TABLE clauth.AggregateGrant (AccountId uniqueidentifier PRIMARY KEY, ExpiresUtc datetime2);
        INSERT directory.Office VALUES (1, 'GUIDANCE', 1), (2, 'OTHER', 1);
        INSERT clauth.AggregateGrant VALUES (@Account, DATEADD(hour, 1, SYSUTCDATETIME()));
        """, new { actor.Account });
    await fixture.ExecuteAsync("CREATE ROLE cl9a_counseling_runtime;");
    if (express)
    {
        var login = $@"{machine}\cl_r4b_counseling";
        if (await fixture.ExecuteScalarAsync<int?>("SELECT SUSER_ID(@Login);", new { Login = login }) is null)
            throw new InvalidOperationException("Expected the existing restricted Windows principal.");
        await fixture.ExecuteAsync($"CREATE USER cl_r4b_counseling FOR LOGIN [{login.Replace("]", "]]")}];");
    }
    else
        await fixture.ExecuteAsync("CREATE USER cl_r4b_counseling WITHOUT LOGIN;");
    await fixture.ExecuteAsync("ALTER ROLE cl9a_counseling_runtime ADD MEMBER cl_r4b_counseling;");
    var definition = File.ReadAllText(Path.Combine(migration, "Eligibility.sql"));
    await fixture.ExecuteAsync(definition[..definition.LastIndexOf("GO", StringComparison.Ordinal)]);
    await fixture.ExecuteAsync(File.ReadAllText(Path.Combine(migration, "Sign.sql")));
    foreach (var table in new[] { "directory.EmployeeServicePeriod", "directory.Office" })
    {
        try
        {
            await fixture.ExecuteAsync($"EXECUTE AS USER='cl_r4b_counseling'; BEGIN TRY EXEC(N'SELECT TOP (0) * FROM {table}'); END TRY BEGIN CATCH REVERT; THROW; END CATCH; REVERT;");
            throw new InvalidOperationException("Unexpected direct ERP permission: " + table);
        }
        catch (SqlException e) when (e.Number == 229)
        {
            Console.WriteLine("PASS direct SELECT denied for " + table);
        }
    }
    // The report bodies are sentinels. The real eligibility SQL and certificate run as the restricted principal.
    await fixture.ExecuteAsync("""
        CREATE PROCEDURE clauth.ReadDirectorDashboardReport
            @account uniqueidentifier, @startDate date, @endDate date, @department varchar(10),
            @employee varchar(7), @program varchar(50), @gender varchar(20), @reason nvarchar(120),
            @type int, @concern int, @status int, @attendance int, @grade int, @section varchar(32)
        AS
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM clauth.AggregateGrant WHERE AccountId=@account AND ExpiresUtc>SYSUTCDATETIME())
                THROW 56602,'Reporting scope is unavailable.',1;
            SELECT N'{"appointments":1}';
        END;
        """);
    await fixture.ExecuteAsync("""
        CREATE PROCEDURE clauth.ReadDirectorReportOptions @account uniqueidentifier, @department varchar(10)
        AS
        BEGIN
            IF NOT EXISTS (SELECT 1 FROM clauth.AggregateGrant WHERE AccountId=@account AND ExpiresUtc>SYSUTCDATETIME())
                THROW 56602,'Reporting scope is unavailable.',1;
            SELECT N'{"departments":["SHAS"]}';
        END;
        """);

    await fixture.ExecuteAsync("""
        GRANT EXECUTE ON clauth.ReadDirectorDashboardReport TO cl9a_counseling_runtime;
        GRANT EXECUTE ON clauth.ReadDirectorReportOptions TO cl9a_counseling_runtime;
        """);
    using var diagnostics = new DiagnosticListener("DashboardAuthorization");
    using var services = new ServiceCollection()
        .AddLogging()
        .AddRouting()
        .AddSingleton(diagnostics)
        .AddSingleton<IConfiguration>(config)
        .AddSingleton<IDbConnectionFactory>(new FixtureConnections(binding.ConnectionString))
        .AddSingleton(new DirectorCalendar(2026))
        .AddSingleton(_ => new AuthorityClient(config, authority))
        .AddSingleton<DirectorManagement>()
        .BuildServiceProvider();
    var app = new ApplicationBuilder(services);
    app.UseRouting();
    app.Use(PolicyGate.Invoke);
    app.UseEndpoints(routes => DirectorManagement.Map(routes, config, combinedCatalog: true));
    var pipeline = app.Build();

    var failed = 0;
    var checks = 0;
    await fixture.ExecuteAsync("""
        INSERT directory.EmployeeServicePeriod VALUES (@Id, 1, 'ACTIVE', DATEADD(day, -30, @Day), NULL);
        """, new { actor.Id, Day = day.ToDateTime(TimeOnly.MinValue) });
    await Check("one current active Guidance period", allow: true);

    var grantExpiry = await ActiveGrantExpiry();
    await fixture.ExecuteAsync("""
        UPDATE directory.EmployeeServicePeriod SET EffectiveTo=@Day WHERE EmployeeID=@Id AND OfficeID=1;
        INSERT directory.EmployeeServicePeriod VALUES (@Id, 2, 'ACTIVE', @Day, NULL);
        """, new { actor.Id, Day = day.ToDateTime(TimeOnly.MinValue) });
    await Check("Guidance period ended with active employment, retained session and unexpired grant", allow: false);
    if (grantExpiry is null || await ActiveGrantExpiry() != grantExpiry)
        throw new InvalidOperationException("The original aggregate grant must remain unexpired after leaving Guidance.");
    Console.WriteLine("PASS the original aggregate grant remained unexpired after both departure requests");

    await fixture.ExecuteAsync("""
        DELETE directory.EmployeeServicePeriod;
        UPDATE directory.Office SET IsActive=0 WHERE OfficeID=1;
        INSERT directory.EmployeeServicePeriod VALUES (@Id, 1, 'ACTIVE', DATEADD(day, -30, @Day), NULL);
        """, new { actor.Id, Day = day.ToDateTime(TimeOnly.MinValue) });
    await Check("one current active employment period in an inactive Guidance Office", allow: false);

    await fixture.ExecuteAsync("""
        DELETE directory.EmployeeServicePeriod;
        UPDATE directory.Office SET IsActive=1 WHERE OfficeID=1;
        """);
    authority.FactsUnavailable = true;
    await Check("no current service period", allow: false);

    await fixture.ExecuteAsync("""
        INSERT directory.EmployeeServicePeriod VALUES
            (@Id, 1, 'ACTIVE', DATEADD(day, -30, @Day), NULL),
            (@Id, 1, 'ACTIVE', DATEADD(day, -1, @Day), NULL);
        """, new { actor.Id, Day = day.ToDateTime(TimeOnly.MinValue) });
    await Check("multiple current service periods", allow: false);
    authority.FactsUnavailable = false;

    await fixture.ExecuteAsync("""
        DELETE directory.EmployeeServicePeriod;
        INSERT directory.EmployeeServicePeriod VALUES
            (@Id, 2, 'ACTIVE', @Day, NULL), ('EMP0302', 1, 'ACTIVE', @Day, NULL);
        """, new { actor.Id, Day = day.ToDateTime(TimeOnly.MinValue) });
    await Check("one current active non-Guidance period with no prior Guidance history", allow: false);
    await Check("forged employee ID must not substitute the eligible employee", allow: false, forged: true);
    await fixture.ExecuteAsync("UPDATE directory.EmployeeServicePeriod SET OfficeID=1,EmploymentStatus='LEAVE' WHERE EmployeeID=@Id;",
        new { actor.Id });
    await Check("one current Guidance period with inactive employment", allow: false);

    await fixture.ExecuteAsync("UPDATE directory.EmployeeServicePeriod SET EmploymentStatus='ACTIVE' WHERE EmployeeID=@Id;",
        new { actor.Id });
    await Check("anonymous", allow: false, expectedStatus: 401, code: "invalid_token", anonymous: true);
    authority.Expired = true;
    await Check("expired session", allow: false, expectedStatus: 401, code: "invalid_token");
    authority.Expired = false;
    await fixture.ExecuteAsync("UPDATE clauth.AggregateGrant SET ExpiresUtc=DATEADD(second,-1,SYSUTCDATETIME()) WHERE AccountId=@Account;",
        new { actor.Account });
    await Check("expired aggregate grant", allow: false);
    await fixture.ExecuteAsync("""
        UPDATE clauth.AggregateGrant SET ExpiresUtc=DATEADD(hour,1,SYSUTCDATETIME()) WHERE AccountId=@Account;
        REVOKE EXECUTE ON clauth.CheckDirectorDashboardService FROM cl9a_counseling_runtime;
        """, new { actor.Account });
    await Check("SQL permission failure", allow: false, expectedStatus: 503, code: "authorization_unavailable");
    await fixture.ExecuteAsync("GRANT EXECUTE ON clauth.CheckDirectorDashboardService TO cl9a_counseling_runtime;");
    await Check("restored signed procedure", allow: true);

    if (failed > 0)
        throw new InvalidOperationException($"{failed} dashboard authorization checks failed.");
    Console.WriteLine($"PASS all {checks} endpoint authorization checks");

    Task<DateTime?> ActiveGrantExpiry() => fixture.QuerySingleOrDefaultAsync<DateTime?>("""
        SELECT ExpiresUtc FROM clauth.AggregateGrant
        WHERE AccountId=@Account AND ExpiresUtc>SYSUTCDATETIME();
        """, new { actor.Account });

    async Task Check(string scenario, bool allow, int expectedStatus = 403, string code = "operation_forbidden",
        bool anonymous = false, bool forged = false)
    {
        await Request("POST", "/api/director/v1/dashboard/report", "appointments");
        await Request("GET", "/api/director/v1/dashboard/filter-options", "departments");

        async Task Request(string method, string path, string resultProperty)
        {
            using var scope = services.CreateScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Connection.RemoteIpAddress = IPAddress.Loopback;
            context.Request.Scheme = "https";
            context.Request.Host = new HostString(host);
            context.Request.Method = method;
            context.Request.Path = path;
            if (!anonymous)
                context.Request.Headers.Authorization = "Bearer " + TestAuthority.Token;
            if (forged)
            {
                context.Request.QueryString = new QueryString("?employeeId=EMP0302");
                context.Request.Headers["X-Employee-Id"] = "EMP0302";
            }
            using var requestBody = new MemoryStream(Encoding.UTF8.GetBytes("{}"));
            if (method == "POST")
            {
                context.Request.ContentType = "application/json";
                context.Request.ContentLength = requestBody.Length;
                context.Request.Body = requestBody;
            }
            using var responseBody = new MemoryStream();
            context.Response.Body = responseBody;
            await pipeline(context);
            // Confirm the policy gate accepted the same fictional actor and session for every request.
            if (expectedStatus != 401 && PolicyGate.Get(context).Actor != actor)
                throw new InvalidOperationException("The request must use the original authenticated session.");
            var body = Encoding.UTF8.GetString(responseBody.ToArray());
            using var json = JsonDocument.Parse(body);
            var result = json.RootElement;
            var passed = allow
                ? context.Response.StatusCode == 200 && result.TryGetProperty(resultProperty, out _)
                : context.Response.StatusCode == expectedStatus && result.EnumerateObject().Count() == 1 &&
                    result.TryGetProperty("code", out var responseCode) && responseCode.GetString() == code;
            checks++;
            if (!passed) failed++;
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {method} {path} | {scenario} | HTTP {context.Response.StatusCode}");
        }
    }
}
finally
{
    await master.ExecuteAsync($"DROP DATABASE [{database}];");
}

sealed class FixtureConnections(string connectionString) : IDbConnectionFactory
{
    public IDbConnection CreateConnection() => new RestrictedFixtureConnection(connectionString);
}

sealed class RestrictedFixtureConnection(string connectionString) : DbConnection
{
    private readonly SqlConnection connection = new(connectionString);
    [AllowNull] public override string ConnectionString
    {
        get => connection.ConnectionString;
        set => throw new NotSupportedException();
    }
    public override string Database => connection.Database;
    public override string DataSource => connection.DataSource;
    public override string ServerVersion => connection.ServerVersion;
    public override ConnectionState State => connection.State;
    public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
    public override void Open() => OpenAsync(CancellationToken.None).GetAwaiter().GetResult();
    public override async Task OpenAsync(CancellationToken ct)
    {
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "EXECUTE AS USER='cl_r4b_counseling';";
        await command.ExecuteNonQueryAsync(ct);
    }
    public override void Close() => connection.Close();
    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => connection.BeginTransaction(isolationLevel);
    protected override DbCommand CreateDbCommand() => connection.CreateCommand();
    protected override void Dispose(bool disposing)
    {
        if (disposing) connection.Dispose();
        base.Dispose(disposing);
    }
}

sealed class TestAuthority(CounselingActor actor, DateOnly day) : ILocalAuthority
{
    internal const string Token = "fictional-dashboard-session";
    internal bool FactsUnavailable { get; set; }
    internal bool Expired { get; set; }

    public Task<CounselingActor?> Authenticate(string? raw, string audience, CancellationToken ct) =>
        Task.FromResult(!Expired && raw == Token && audience == AuthorityClient.CounselingAudience ? actor : null);

    public Task<ErpFacts?> Facts(string token, string purpose, string id, CancellationToken ct, string? schoolYear) =>
        Task.FromResult<ErpFacts?>(!FactsUnavailable && token == Token && purpose == "employee_service" && id == actor.Id
            ? new(day, null, new("ACTIVE", day.AddDays(-30), null)) : null);

    public Task<DirectorFact?> DirectorFacts(string token, string? employee, string department, int year,
        string? program, int? grade, string capability, CancellationToken ct) => throw new NotSupportedException();

    public Task<int> ConsumeDirectorProof(string token, string operation, string target, byte[] digest,
        CancellationToken ct) => throw new NotSupportedException();
}
