using System.Net.Security;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Dapper;
using Microsoft.Data.SqlClient;

#if COUNSELLINK_ERP
namespace CounselLink.Erp.Hosting;
#else
namespace CounselLink.Hosting;
#endif

internal static class HostedStage
{
    internal const string Profile = "SmartAspSynthetic";
    internal const string Origin = "https://dave55-001-site1.etempurl.com";
    internal const string Host = "dave55-001-site1.etempurl.com";
    internal const string Database = "db_ad0f7f_counsellinkdev";
    internal const string SqlServer = "tcp:sql5080.site4now.net";
    internal const string ServicedSqlBuild = "15.0.4510.2";
    private const string SyntheticSqlExceptionBuild = "15.0.4430.1";

    internal static string? ApprovedSqlBuildException(IConfiguration config) =>
        Enabled(config) && config["HostedSynthetic:ApprovedSqlBuildException"] == SyntheticSqlExceptionBuild
            ? SyntheticSqlExceptionBuild : null;

    internal static bool Enabled(IConfiguration config) =>
        config["HostedSynthetic:Profile"] == Profile &&
        config["HostedSynthetic:AcceptSharedPrivilegedSql"] == "true";

    internal static void Admit(WebApplicationBuilder builder)
    {
        if (!string.Equals(builder.Environment.EnvironmentName, Profile, StringComparison.Ordinal) ||
            !Enabled(builder.Configuration))
            throw new InvalidOperationException("The explicit SmartASP synthetic profile and shared-login acknowledgment are required.");
        if (string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_FORWARDEDHEADERS_ENABLED"), "true",
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The SmartASP profile requires direct IIS HTTPS.");
        foreach (var assembly in new[] { typeof(object).Assembly, typeof(WebApplication).Assembly })
        {
            var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (version is null || version.Split(['-', '+'], 2)[0] != "10.0.15")
                throw new InvalidOperationException("The reviewed .NET and ASP.NET Core 10.0.15 runtimes are required.");
        }
    }

    internal static bool Trusted(HttpContext context) =>
        context.Request.IsHttps &&
        string.Equals(context.Request.Host.Value, Host, StringComparison.OrdinalIgnoreCase) &&
        !context.Request.Headers.Keys.Any(static name =>
            name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("X-Original-", StringComparison.OrdinalIgnoreCase));

    internal static Uri Endpoint(IConfiguration config, string key, string path = "/") =>
        Uri.TryCreate(config[key], UriKind.Absolute, out var uri) &&
        uri.AbsoluteUri.Equals(Origin + path, StringComparison.Ordinal)
            ? uri : throw new InvalidOperationException("A hosted service endpoint differs from the approved origin and path.");

    internal static SocketsHttpHandler HttpHandler(IConfiguration config)
    {
        var pin = config["HostedSynthetic:WebsiteCertificateSha256"];
        if (pin is not { Length: 64 } || !pin.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("The approved website certificate SHA-256 pin is required.");
        var hash = Convert.FromHexString(pin);
        return new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                    errors == SslPolicyErrors.None && certificate is X509Certificate2 leaf &&
                    CryptographicOperations.FixedTimeEquals(leaf.GetCertHash(HashAlgorithmName.SHA256), hash)
            }
        };
    }

    internal static string Connection(IConfiguration config, bool enlist)
    {
        if (config["HostedSynthetic:SimpleLogin"] == "true")
        {
            var configured = config.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(configured))
                throw new InvalidOperationException("A protected DefaultConnection setting is required.");
            var connection = new SqlConnectionStringBuilder(configured);
            if (!new[] { SqlServer, SqlServer[4..], SqlServer + ",1433", SqlServer[4..] + ",1433" }
                    .Contains(connection.DataSource, StringComparer.OrdinalIgnoreCase) ||
                connection.InitialCatalog != Database || connection.IntegratedSecurity ||
                string.IsNullOrWhiteSpace(connection.UserID) || string.IsNullOrWhiteSpace(connection.Password) ||
                connection.AttachDBFilename.Length != 0 || connection.FailoverPartner.Length != 0 ||
                !string.IsNullOrEmpty(connection.HostNameInCertificate) || !string.IsNullOrEmpty(connection.ServerCertificate))
                throw new InvalidOperationException("DefaultConnection must use the approved SmartASP SQL host and database.");
            connection.Encrypt = SqlConnectionEncryptOption.Mandatory;
            connection.TrustServerCertificate = false;
            connection.PersistSecurityInfo = false;
            connection.Enlist = enlist;
            connection.ConnectRetryCount = 0;
            return connection.ConnectionString;
        }

        var username = config["HostedSynthetic:SqlUser"];
        var password = config["HostedSynthetic:SqlPassword"];
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("Protected SmartASP SQL credentials are required.");
        return new SqlConnectionStringBuilder
        {
            DataSource = SqlServer, InitialCatalog = Database, UserID = username, Password = password,
            Encrypt = SqlConnectionEncryptOption.Mandatory, TrustServerCertificate = false,
            Enlist = enlist, ConnectRetryCount = 0, ConnectTimeout = 5, PersistSecurityInfo = false
        }.ConnectionString;
    }

    internal static Task VerifySql(System.Data.IDbConnection connection, IConfiguration config) =>
        connection.ExecuteAsync(new CommandDefinition("""
        IF ISNULL(CONVERT(varchar(32),SERVERPROPERTY('ProductVersion')),'')
            NOT IN (@Build,COALESCE(@ApprovedException,@Build))
            THROW 56001,'Hosted SQL servicing gate refused the server build.',1;
        IF DB_NAME()<>@Database
            OR ISNULL(CONVERT(varchar(40),CONNECTIONPROPERTY('net_transport')),'')<>'TCP'
            OR ISNULL(CONVERT(varchar(40),CONNECTIONPROPERTY('auth_scheme')),'')<>'SQL'
            OR ISNULL(IS_SRVROLEMEMBER('sysadmin'),1)<>0
            OR NOT EXISTS (SELECT 1 FROM sys.databases WHERE database_id=DB_ID()
              AND compatibility_level=150 AND collation_name='SQL_Latin1_General_CP1_CI_AS'
              AND snapshot_isolation_state=0 AND is_read_committed_snapshot_on=0
              AND is_trustworthy_on=0 AND is_db_chaining_on=0)
            OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.CombinedSynthetic'
              AND CONVERT(varchar(36),value)='e4475aa9-0ccc-42e4-b319-960cf3ee86fd')
            OR NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.RuntimeBoundary'
              AND CONVERT(varchar(16),value)='9A.1B')
            THROW 56001,'Hosted synthetic SQL target refused.',1;
        """, new { Build = ServicedSqlBuild, ApprovedException = ApprovedSqlBuildException(config), Database },
            commandTimeout: 5));
}
