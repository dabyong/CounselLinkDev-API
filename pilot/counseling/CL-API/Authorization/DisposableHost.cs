using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using Dapper;
using CounselLink.Hosting;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Authorization;

internal static class DisposableHost
{
    internal const string Database = "CounselLinkDev";

    internal static void Configure(WebApplicationBuilder builder)
    {
        var restricted = RestrictedRuntime.Enabled(builder.Configuration);
        if ((!builder.Environment.IsEnvironment("Synthetic") && !restricted) || builder.Configuration["Phase5D:Enabled"] != "true" ||
            !Framework(typeof(object), "Microsoft.NETCore.App") ||
            !Framework(typeof(WebApplication), "Microsoft.AspNetCore.App") ||
            !Uri.TryCreate(builder.Configuration["Phase5D:Endpoint"], UriKind.Absolute, out var address) ||
            address.Scheme != "https" || address.Host != "localhost" || address.Port <= 1024 ||
            address.AbsolutePath != "/" || address.UserInfo.Length + address.Query.Length + address.Fragment.Length != 0)
            throw new InvalidOperationException("The guarded Phase 5D HTTPS runtime is required.");

        var connection = new SqlConnectionStringBuilder(restricted
            ? RestrictedRuntime.Connection(builder.Configuration, erp: false, enlist: true)
            : builder.Configuration.GetConnectionString("DefaultConnection"));
        if (!restricted && (connection.InitialCatalog != Database || connection.DataSource != @"lpc:.\CLSTAGING" ||
            !connection.IntegratedSecurity || connection.AttachDBFilename.Length != 0 ||
            connection.UserID.Length + connection.Password.Length != 0 || connection.FailoverPartner.Length != 0 ||
            connection.ConnectRetryCount != 0 || connection.MultipleActiveResultSets || !connection.Enlist || connection.TrustServerCertificate))
            throw new InvalidOperationException("Counseling database connection refused.");

        var tls = X509CertificateLoader.LoadPkcs12FromFile(
            builder.Configuration["Phase5D:TlsCertificate"] ?? throw new InvalidOperationException("HTTPS certificate required."),
            builder.Configuration["Phase5D:TlsPassword"], X509KeyStorageFlags.UserKeySet);
        builder.WebHost.PreferHostingUrls(false);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 1024 * 1024;
            options.Listen(IPAddress.Loopback, address.Port, listen => listen.UseHttps(tls));
        });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.None);
        builder.Logging.AddFilter("CounselLink.API.Controllers", LogLevel.None);
    }

    private static bool Framework(Type type, string framework)
    {
        var directory = Path.GetDirectoryName(type.Assembly.Location);
        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT_X64");
        return !string.IsNullOrWhiteSpace(root) && string.Equals(directory,
            Path.GetFullPath(Path.Combine(root, "shared", framework, "10.0.15")), StringComparison.OrdinalIgnoreCase) &&
            type.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                .StartsWith("10.0.15", StringComparison.Ordinal) == true;
    }

    internal static async Task CheckSql(IConfiguration configuration)
    {
        var hosted = HostedStage.Enabled(configuration);
        var restricted = RestrictedRuntime.Enabled(configuration);
        var binding = restricted ? RestrictedRuntime.Connection(configuration, erp: false, enlist: true)
            : hosted ? HostedStage.Connection(configuration, enlist: true)
            : configuration.GetConnectionString("DefaultConnection");
        await using var connection = new SqlConnection(binding);
        if (restricted)
            await RestrictedRuntime.VerifySql(connection, erp: false);
        if (hosted)
        {
            await connection.OpenAsync();
            await HostedStage.VerifySql(connection, configuration);
        }
        var valid = await connection.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM sys.extended_properties
            WHERE class=0 AND name='CounselLink.SyntheticStaging'
              AND CONVERT(varchar(36),value)='058bc56c-9362-4bb0-8881-80063647dc7a'
              AND EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.CombinedSynthetic' AND CONVERT(varchar(36),value)='e4475aa9-0ccc-42e4-b319-960cf3ee86fd')
              AND (@hosted=1 OR @restricted=1 OR (DB_NAME()='CounselLinkDev'
              AND CONVERT(sysname,SERVERPROPERTY('InstanceName'))='CLSTAGING'
              AND CONVERT(varchar(32),SERVERPROPERTY('ProductVersion'))='15.0.4510.2'
              AND CONVERT(int,SERVERPROPERTY('ProductMajorVersion'))=15
              AND CONVERT(int,SERVERPROPERTY('EngineEdition'))=4
              AND CONNECTIONPROPERTY('net_transport')='Shared memory'
              AND CONNECTIONPROPERTY('auth_scheme') IN ('NTLM','KERBEROS','NEGOTIATE')
              AND ISNULL(IS_MEMBER('cl9a_counseling_runtime'),0)=1
              AND ISNULL(IS_MEMBER('cl9a_security_operator'),0)=0
              AND ISNULL(IS_MEMBER('cl9a_migration'),0)=0 AND ISNULL(IS_MEMBER('cl9a_maintenance'),0)=0
              AND ISNULL(IS_MEMBER('cl9a_erp_runtime'),0)=0
              AND ISNULL(IS_MEMBER('cl9a_erp_security_operator'),0)=0
              AND ISNULL(IS_MEMBER('cl9a_erp_migration'),0)=0
              AND ISNULL(IS_MEMBER('db_accessadmin'),0)=0 AND ISNULL(IS_MEMBER('db_securityadmin'),0)=0
              AND ISNULL(IS_MEMBER('db_ddladmin'),0)=0 AND ISNULL(IS_MEMBER('db_datareader'),0)=0
              AND ISNULL(IS_MEMBER('db_datawriter'),0)=0
              AND ISNULL(HAS_PERMS_BY_NAME('auth.Account','OBJECT','SELECT'),0)=0
              AND ISNULL(HAS_PERMS_BY_NAME('auth.CreateAuthoritySession','OBJECT','EXECUTE'),0)=0
              AND ISNULL(IS_MEMBER('db_owner'),0)=0 AND ISNULL(IS_SRVROLEMEMBER('sysadmin'),0)=0
              AND ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','ALTER ANY USER'),1)=0
              AND ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE PROCEDURE'),1)=0
              AND ISNULL(HAS_PERMS_BY_NAME('dbo.Appointment','OBJECT','INSERT'),1)=0
              AND ISNULL(HAS_PERMS_BY_NAME('dbo.Appointment','OBJECT','UPDATE'),1)=0
              AND ISNULL(HAS_PERMS_BY_NAME('dbo.Appointment','OBJECT','DELETE'),1)=0))
              AND HAS_PERMS_BY_NAME('clauth.RecordAssignedAppointmentScope','OBJECT','EXECUTE')=1
              AND HAS_PERMS_BY_NAME('clauth.OpenStudentIntake','OBJECT','EXECUTE')=1
              AND HAS_PERMS_BY_NAME('clauth.SetRequestedAppointmentOwner','OBJECT','EXECUTE')=1
              AND HAS_PERMS_BY_NAME('clauth.WritePersonalCalendarRange','OBJECT','EXECUTE')=1
              AND EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.RuntimeBoundary'
                         AND CONVERT(varchar(16),value)='9A.1B')
              AND EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150
                         AND is_trustworthy_on=0 AND is_db_chaining_on=0)
              AND ((@restricted=0 AND (SELECT COUNT(*) FROM clauth.SchemaMigration)=9)
                  OR (@restricted=1 AND (SELECT COUNT(*) FROM clauth.SchemaMigration)=10
                      AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='010-r4b-confirmed-transfer-authority'
                       AND ScriptSha256=0xB380865871DD4729088DD035182C09B8BBF3F45871F876FCA48EE267D3E4CAEF))
                  OR (@restricted=1 AND (SELECT COUNT(*) FROM clauth.SchemaMigration)=11
                      AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='010-r4b-confirmed-transfer-authority'
                       AND ScriptSha256=0xB380865871DD4729088DD035182C09B8BBF3F45871F876FCA48EE267D3E4CAEF)
                      AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='011-r4b-confirmed-transfer-workflow'
                       AND ScriptSha256=0xDE39D6AECDD4252D9EA2C49776B94E57C5ACD36DD7906988957069B2271B20FE))
                  OR (@restricted=1 AND ((@directorRevision=0 AND (SELECT COUNT(*) FROM clauth.SchemaMigration)=12)
                      OR (@directorRevision=1 AND (SELECT COUNT(*) FROM clauth.SchemaMigration)=21
                          AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='021-director-cross-department' AND ScriptSha256=0x9B225BAE4968086DE1427AAC808A712262FA6997F44ED7EE4AFAC4EA5605562E)
                          AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='020-director-school-model' AND ScriptSha256=0x7BF3BA8194820CA19CD0548E2B3EFC74577298FC3E0001E0407555D20BC781EB)
                          AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='019-director-assignment-scope'
                            AND ScriptSha256=0x05108E7FE4492C3807703FE60BC83173BB0A871BC99CF7519E8F155C76EB1110)
                          AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='018-director-dashboard-scope'
                            AND ScriptSha256=0x8C79075CC20443DDCDDBA71C915403EB7425A33556C785CE16A7A18E890FB627)
                          AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='017-schoolwide-director'
                            AND ScriptSha256=0xDB2B599D26282E2CD313184681EF3E570D9AB7D81CB373572D6353B6CA611735)
                          AND HAS_PERMS_BY_NAME('clauth.DirectorScope','OBJECT','SELECT')=1
                          AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='016-director-dashboard-service-boundary'
                            AND ScriptSha256=0x1B9EEE9D9D8C237A67561193E6CAA347194ADF8123E38E756CF7A6B4AAC80DC9)
                          AND HAS_PERMS_BY_NAME('clauth.CheckDirectorDashboardService','OBJECT','EXECUTE')=1
                          AND ISNULL(HAS_PERMS_BY_NAME('directory.Office','OBJECT','SELECT'),0)=0
                          AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='015-director-phase26-reads'
                            AND ScriptSha256=0xE3E2AE7DB3FDABF7A709B31814DE58F403DEE01C99F12B2E4B22D75CBC5CB08B)
                          AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='014-director-phase2-erp-boundary'
                            AND ScriptSha256=0xD919448E267A0017937CA5C3B10515360ADDE5626683A1F8D3012FF89B597C7C)
                          AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='013-director-phase2'
                            AND ScriptSha256=0x89F6B7C048B637860060D21ABF7C65FAEDFB08D60877E6C45296021FBF9B91D0)))
                      AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='010-r4b-confirmed-transfer-authority'
                       AND ScriptSha256=0xB380865871DD4729088DD035182C09B8BBF3F45871F876FCA48EE267D3E4CAEF)
                      AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='011-r4b-confirmed-transfer-workflow'
                       AND ScriptSha256=0xDE39D6AECDD4252D9EA2C49776B94E57C5ACD36DD7906988957069B2271B20FE)
                      AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='012-rev11-direct-confirmed-transfer'
                       AND ScriptSha256=0x4AE642266FA46D1A2949CD55887D5E7082372F7818E1932EE9CCAA74C8C28531)))
              AND (@workflow=0 OR (EXISTS(SELECT 1 FROM clauth.SchemaMigration
                WHERE VersionKey='012-rev11-direct-confirmed-transfer' AND ScriptSha256=0x4AE642266FA46D1A2949CD55887D5E7082372F7818E1932EE9CCAA74C8C28531)
                AND HAS_PERMS_BY_NAME('clauth.ExecuteDirectConfirmedTransfer','OBJECT','EXECUTE')=1
                AND HAS_PERMS_BY_NAME('clauth.ReadDirectConfirmedTransfers','OBJECT','EXECUTE')=1
                AND HAS_PERMS_BY_NAME('clauth.ReadDirectConfirmedTransferNotices','OBJECT','EXECUTE')=1
                AND ISNULL(HAS_PERMS_BY_NAME('clauth.CreateConfirmedTransfer','OBJECT','EXECUTE'),0)=0
                AND ISNULL(HAS_PERMS_BY_NAME('clauth.DecideConfirmedTransfer','OBJECT','EXECUTE'),0)=0
                AND ISNULL(HAS_PERMS_BY_NAME('clauth.ReadConfirmedTransferReconcile','OBJECT','EXECUTE'),0)=0
                AND ISNULL(HAS_PERMS_BY_NAME('clauth.ReadConfirmedTransfers','OBJECT','EXECUTE'),0)=0
                AND ISNULL(HAS_PERMS_BY_NAME('clauth.ReadConfirmedTransferNotices','OBJECT','EXECUTE'),0)=0
                AND ISNULL(HAS_PERMS_BY_NAME('clauth.CheckDirectConfirmedTransferAuthority','OBJECT','EXECUTE'),0)=0))
              AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='001-counseling-authorization'
                AND ScriptSha256=0xC0EE6407BFAFC725182F29981CB72E48A106083DDA03C595289DA0581E6D31DF)
              AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='002-clinical-authorization'
                AND ScriptSha256=0xD98DCE453C3338247C9C8725C8CB3AE9DF6C07B1709BD46420910ECC63E92A9A)
              AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='003-director-management'
                AND ScriptSha256=0xE65AF1639F5A77F2C5104A36128851EE98FB71A69C50C25D4692F243A3EB40FD)
              AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='004-effective-scope-clinical'
                AND ScriptSha256=0xA693E1C9C7C746F10EA1CC1113EDB0FD7B29CB29864A0263D35A90AFEFC29A8B)
              AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='005-operational-appointments'
                  AND ScriptSha256=0x05EE3DD8B86F309DDDDB7E5D91F0845EDF238C2387F0E89D2FDD8F04AFFF60A1)
              AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='006-clinical-case-responsibility'
                  AND ScriptSha256=0x544F3192A5C0426F59D23317A8A272F20566491F5AE30D0C8E3ECB84818713B4)
              AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='007-configurable-scheduling'
                  AND ScriptSha256=0xAF0F83A0D6E71B9D48D99A55CD104D6805027A9DA46E7695FE83DCC3069F127A)
              AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='008-r1a-clinical-completion-integrity'
                  AND ScriptSha256=0x6C64297522F41F564CABEDAD37A0B1AC781E77F2671B4E13FCA0AF95E438D30D)
              AND EXISTS(SELECT 1 FROM clauth.SchemaMigration WHERE VersionKey='009-r1b-historical-department-ownership'
                  AND ScriptSha256=0x5F3D5FC08F48753D02E0C065827D7AE54F8E130D372FE90092E179CFC951DFB5);
            """, new { hosted, restricted, directorRevision = RestrictedRuntime.DirectorRevision(configuration), workflow = ConfirmedTransfers.Enabled(configuration) });
        if (valid != 1) throw new InvalidOperationException("Counseling startup fixture refused.");
        if (configuration["Phase73B:CaseTransfersEnabled"]!="true" &&
            await connection.ExecuteScalarAsync<bool>("""
                SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM clauth.CaseTransferEvent) THEN 1 ELSE 0 END);
                """))
            throw new InvalidOperationException("Transferred care requires the matching authorization runtime.");
    }

    internal static bool TrustedRequest(HttpContext context, IConfiguration configuration) => HostedStage.Enabled(configuration)
        ? HostedStage.Trusted(context) : context.Request.IsHttps &&
        IPAddress.Loopback.Equals(context.Connection.RemoteIpAddress) &&
        string.Equals(context.Request.Host.Value, new Uri(configuration["Phase5D:Endpoint"]!).Authority, StringComparison.Ordinal) &&
        !context.Request.Headers.Keys.Any(name => name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase));
}
