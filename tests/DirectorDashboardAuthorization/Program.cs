using System.Data;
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
var day = new DateOnly(2026, 12, 14);
var actor = new CounselingActor(Guid.NewGuid(), Guid.NewGuid(), "EMP0307", false);
var authority = new TestAuthority(actor, day);
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Phase5D:Endpoint"] = "https://" + host,
    ["Phase73A:OperationsEnabled"] = "true",
    ["R4BRestricted:Enabled"] = "true",
    ["DirectorPhase2:VerificationEnabled"] = "true"
}).Build();

var binding = new SqlConnectionStringBuilder
{
    DataSource = @"(localdb)\CounselLinkDashboardAuth",
    InitialCatalog = "master",
    IntegratedSecurity = true,
    Encrypt = SqlConnectionEncryptOption.Optional,
    Pooling = false
};
await using var master = new SqlConnection(binding.ConnectionString);
await master.OpenAsync();
var isLocalDb2019 = await master.ExecuteScalarAsync<int>("""
    SELECT CASE WHEN CONVERT(int,SERVERPROPERTY('IsLocalDB'))=1
        AND CONVERT(int,SERVERPROPERTY('ProductMajorVersion'))=15 THEN 1 ELSE 0 END;
    """);
if (isLocalDb2019 != 1)
    throw new InvalidOperationException("Expected the dedicated SQL Server 2019 LocalDB instance.");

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
    // The reads are sentinels. Authorization runs the real service-period query on SQL Server.
    await fixture.ExecuteAsync("""
        CREATE PROCEDURE clauth.ReadDirectorDashboardReport
            @account uniqueidentifier, @startDate date, @endDate date, @department varchar(10),
            @employee varchar(7), @program varchar(50), @gender varchar(20), @reason nvarchar(120),
            @type int, @concern int, @status int, @attendance int, @grade int, @section varchar(32)
        AS
            SELECT N'{"appointments":1}' WHERE EXISTS (
                SELECT 1 FROM clauth.AggregateGrant WHERE AccountId=@account AND ExpiresUtc>SYSUTCDATETIME());
        """);
    await fixture.ExecuteAsync("""
        CREATE PROCEDURE clauth.ReadDirectorReportOptions @account uniqueidentifier, @department varchar(10)
        AS
            SELECT N'{"departments":["SHAS"]}' WHERE EXISTS (
                SELECT 1 FROM clauth.AggregateGrant WHERE AccountId=@account AND ExpiresUtc>SYSUTCDATETIME());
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
    await Check("no current service period", allow: false);

    await fixture.ExecuteAsync("""
        INSERT directory.EmployeeServicePeriod VALUES
            (@Id, 1, 'ACTIVE', DATEADD(day, -30, @Day), NULL),
            (@Id, 1, 'ACTIVE', DATEADD(day, -1, @Day), NULL);
        """, new { actor.Id, Day = day.ToDateTime(TimeOnly.MinValue) });
    await Check("multiple current service periods", allow: false);

    if (failed > 0)
        throw new InvalidOperationException($"{failed} dashboard authorization checks failed.");
    Console.WriteLine("PASS all 10 endpoint authorization checks");

    Task<DateTime?> ActiveGrantExpiry() => fixture.QuerySingleOrDefaultAsync<DateTime?>("""
        SELECT ExpiresUtc FROM clauth.AggregateGrant
        WHERE AccountId=@Account AND ExpiresUtc>SYSUTCDATETIME();
        """, new { actor.Account });

    async Task Check(string scenario, bool allow)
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
            context.Request.Headers.Authorization = "Bearer " + TestAuthority.Token;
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
            if (PolicyGate.Get(context).Actor != actor)
                throw new InvalidOperationException("The request must use the original authenticated session.");
            var body = Encoding.UTF8.GetString(responseBody.ToArray());
            using var json = JsonDocument.Parse(body);
            var result = json.RootElement;
            var passed = allow
                ? context.Response.StatusCode == 200 && result.TryGetProperty(resultProperty, out _)
                : context.Response.StatusCode == 403 && result.EnumerateObject().Count() == 1 &&
                    result.TryGetProperty("code", out var code) && code.GetString() == "operation_forbidden";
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
    public IDbConnection CreateConnection() => new SqlConnection(connectionString);
}

sealed class TestAuthority(CounselingActor actor, DateOnly day) : ILocalAuthority
{
    internal const string Token = "fictional-dashboard-session";

    public Task<CounselingActor?> Authenticate(string? raw, string audience, CancellationToken ct) =>
        Task.FromResult(raw == Token && audience == AuthorityClient.CounselingAudience ? actor : null);

    public Task<ErpFacts?> Facts(string token, string purpose, string id, CancellationToken ct, string? schoolYear) =>
        Task.FromResult<ErpFacts?>(token == Token && purpose == "employee_service" && id == actor.Id
            ? new(day, null, new("ACTIVE", day.AddDays(-30), null)) : null);

    public Task<DirectorFact?> DirectorFacts(string token, string? employee, string department, int year,
        string? program, int? grade, string capability, CancellationToken ct) => throw new NotSupportedException();

    public Task<int> ConsumeDirectorProof(string token, string operation, string target, byte[] digest,
        CancellationToken ct) => throw new NotSupportedException();
}
