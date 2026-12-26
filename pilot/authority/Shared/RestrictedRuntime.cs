using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;

#if COUNSELLINK_ERP
namespace CounselLink.Erp.Hosting;
#else
namespace CounselLink.Hosting;
#endif

internal static class RestrictedRuntime
{
    internal const string Profile = "R4BRestricted";
    internal const string Database = "CounselLink_PhaseR4B_Verify";
    internal const string DirectorDatabase = "CounselLink_DirectorPhase29G";
    internal const string DirectorMarker = "DIRECTOR-PHASE2-012";
    internal static bool DirectorRevision(IConfiguration configuration) =>
        Enabled(configuration) && configuration["DirectorPhase2:VerificationEnabled"]=="true";
    internal const string Marker = "R4B-REV11-20261206";

    internal static bool Enabled(IConfiguration configuration) =>
        configuration["R4BRestricted:Enabled"] == "true" && configuration["HostedSynthetic:Profile"] is null;

    internal static bool Admit(WebApplicationBuilder builder)
    {
        var selected = builder.Environment.IsEnvironment(Profile);
        var optedIn = builder.Configuration["R4BRestricted:Enabled"] == "true";
        if (selected != optedIn || selected &&
            (builder.Configuration["HostedSynthetic:Profile"] is not null ||
             builder.Configuration["HostedSynthetic:SimpleLogin"] is not null ||
             builder.Configuration["HostedSynthetic:AcceptSharedPrivilegedSql"] is not null ||
             string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_FORWARDEDHEADERS_ENABLED"),
                 "true", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The explicit local R4B restricted environment and opt-in must match.");
        return selected;
    }

    internal static string Connection(IConfiguration configuration, bool erp, bool enlist)
    {
        var name = erp ? "R4BErp" : "R4BCounseling";
        var configured = configuration.GetConnectionString(name);
        if (string.IsNullOrWhiteSpace(configured))
            throw new InvalidOperationException($"The required {name} runtime binding is missing.");
        SqlConnectionStringBuilder binding;
        try { binding = new SqlConnectionStringBuilder(configured); }
        catch (ArgumentException) { throw new InvalidOperationException($"Invalid {name} runtime binding."); }
        var localServer = $@"lpc:{Environment.MachineName}\SQLEXPRESS";
        var catalog=DirectorRevision(configuration) ? DirectorDatabase : Database;
        if (!string.Equals(binding.DataSource, localServer, StringComparison.OrdinalIgnoreCase) ||
            binding.InitialCatalog != catalog || !binding.IntegratedSecurity ||
            binding.UserID.Length != 0 || binding.Password.Length != 0 || binding.AttachDBFilename.Length != 0 ||
            binding.FailoverPartner.Length != 0 || binding.MultipleActiveResultSets || binding.TrustServerCertificate ||
            binding.WorkstationID.Length != 0 || !string.IsNullOrEmpty(binding.HostNameInCertificate) ||
            !string.IsNullOrEmpty(binding.ServerCertificate))
            throw new InvalidOperationException($"The {name} binding must use Windows shared memory and the disposable R4B catalog.");
        return new SqlConnectionStringBuilder
        {
            DataSource = localServer, InitialCatalog = catalog, IntegratedSecurity = true,
            Enlist = enlist, Encrypt = SqlConnectionEncryptOption.Optional, Pooling = false,
            ConnectTimeout = 5, ConnectRetryCount = 0, PersistSecurityInfo = false,
            ApplicationName = erp ? "CounselLink R4B ERP authority" : "CounselLink R4B counseling"
        }.ConnectionString;
    }

    internal static async Task VerifyStartup(IConfiguration configuration, bool erp)
    {
        await using var connection = new SqlConnection(Connection(configuration, erp, enlist: false));
        await connection.OpenAsync();
        await VerifySql(connection, erp);
    }

    internal static async Task VerifySql(IDbConnection connection, bool erp, CancellationToken ct = default)
    {
        var user = erp ? "cl_r4b_erp" : "cl_r4b_counseling";
        var login = $@"{Environment.MachineName}\{user}";
        var role = erp ? "cl9a_erp_runtime" : "cl9a_counseling_runtime";
        var other = erp ? "cl9a_counseling_runtime" : "cl9a_erp_runtime";
        var directorRevision=connection.Database==DirectorDatabase;
        var catalog=directorRevision ? DirectorDatabase : Database;
        await connection.ExecuteAsync(new CommandDefinition("""
            IF DB_NAME()<>@database OR ISNULL(CONVERT(sysname,SERVERPROPERTY('InstanceName')),'')<>'SQLEXPRESS'
             OR ISNULL(CONVERT(varchar(32),SERVERPROPERTY('ProductVersion')),'')<>'15.0.2000.5'
             OR ISNULL(CONVERT(int,SERVERPROPERTY('EngineEdition')),0)<>4
             OR ISNULL(CONVERT(varchar(40),CONNECTIONPROPERTY('net_transport')),'')<>'Shared memory'
             OR ISNULL(CONVERT(varchar(40),CONNECTIONPROPERTY('auth_scheme')),'') NOT IN ('NTLM','KERBEROS','NEGOTIATE')
             OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=150
                AND collation_name='SQL_Latin1_General_CP1_CI_AS' AND containment=0 AND snapshot_isolation_state=0
                AND is_read_committed_snapshot_on=0 AND is_trustworthy_on=0 AND is_db_chaining_on=0)
             OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.R4BDisposable'
                AND CONVERT(varchar(64),value)=@marker)
             OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.CombinedSynthetic'
                AND CONVERT(varchar(36),value)='e4475aa9-0ccc-42e4-b319-960cf3ee86fd')
             OR (@directorRevision=1 AND NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0
                 AND name='CounselLink.DirectorPhase2Disposable' AND CONVERT(varchar(64),value)=@directorMarker))
             OR (@directorRevision=1 AND NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0
                 AND name='CounselLink.DirectorPhase26Disposable' AND CONVERT(varchar(64),value)='DIRECTOR-PHASE26-014'))
             OR (@directorRevision=1 AND NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.DirectorPhase29GDisposable' AND CONVERT(varchar(64),value)='DIRECTOR-PHASE29G-HANDSON'))
             OR NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name='CounselLink.RuntimeBoundary'
                AND CONVERT(varchar(16),value)='9A.1B')
             THROW 56540,'R4B disposable connection guard refused.',1;
            IF ORIGINAL_LOGIN()<>@login OR SUSER_SNAME()<>@login OR USER_NAME()<>@user
             OR ISNULL(IS_MEMBER(@role),0)<>1 OR ISNULL(IS_MEMBER(@other),0)<>0
             OR ISNULL(IS_SRVROLEMEMBER('sysadmin'),0)<>0
             OR ISNULL(HAS_PERMS_BY_NAME(NULL,'SERVER','CONTROL SERVER'),0)<>0
             OR ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CONTROL'),0)<>0
             OR ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','ALTER ANY USER'),0)<>0
             OR ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CREATE PROCEDURE'),0)<>0
             OR EXISTS(SELECT 1 FROM sys.user_token WHERE type='DATABASE ROLE' AND name NOT IN ('public',@role))
             OR ISNULL(HAS_PERMS_BY_NAME('clauth.CheckConfirmedTransferAuthority','OBJECT','EXECUTE'),0)<>0
             OR ISNULL(HAS_PERMS_BY_NAME('clauth.CheckDirectConfirmedTransferAuthority','OBJECT','EXECUTE'),0)<>0
             OR (@erp=1 AND (ISNULL(HAS_PERMS_BY_NAME('clauth.ExecuteDirectConfirmedTransfer','OBJECT','EXECUTE'),0)<>0
               OR ISNULL(HAS_PERMS_BY_NAME('clauth.ReadDirectConfirmedTransfers','OBJECT','EXECUTE'),0)<>0
               OR ISNULL(HAS_PERMS_BY_NAME('clauth.ReadDirectConfirmedTransferNotices','OBJECT','EXECUTE'),0)<>0))
             OR (@erp=0 AND (ISNULL(HAS_PERMS_BY_NAME('academic.Enrollment','OBJECT','SELECT'),0)<>0
               OR ISNULL(HAS_PERMS_BY_NAME('directory.EmployeeServicePeriod','OBJECT','SELECT'),0)<>0
               OR ISNULL(HAS_PERMS_BY_NAME('auth.Account','OBJECT','SELECT'),0)<>0
               OR ISNULL(HAS_PERMS_BY_NAME('dbo.Appointment','OBJECT','UPDATE'),0)<>0))
             OR (@erp=1 AND (ISNULL(HAS_PERMS_BY_NAME('dbo.Appointment','OBJECT','SELECT'),0)<>0
               OR ISNULL(HAS_PERMS_BY_NAME('clauth.PermissionGrant','OBJECT','SELECT'),0)<>0))
             THROW 56541,'R4B restricted runtime identity refused.',1;
            """, new { database = catalog, marker = Marker, directorRevision, directorMarker = DirectorMarker, login, user, role, other, erp },
            commandTimeout: 5, cancellationToken: ct));
    }
}
