using System.Data;
using CounselLink.Hosting;
using Microsoft.Data.SqlClient;

namespace CounselLink.API.Data;

/// <summary>
/// SQL Server implementation of <see cref="IDbConnectionFactory"/> reading the
/// "DefaultConnection" connection string from configuration.
/// </summary>
public sealed class SqlConnectionFactory : IDbConnectionFactory
{
    private readonly string _connectionString;

    public SqlConnectionFactory(IConfiguration configuration)
    {
        _connectionString = RestrictedRuntime.Enabled(configuration)
            ? RestrictedRuntime.Connection(configuration, erp: false, enlist: true)
            : HostedStage.Enabled(configuration) ? HostedStage.Connection(configuration, enlist: true)
            : configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException(
                "Connection string 'DefaultConnection' was not found in configuration.");
    }

    public IDbConnection CreateConnection() => new SqlConnection(_connectionString);
}
