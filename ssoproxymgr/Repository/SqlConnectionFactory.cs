using System.Data.Common;
using gd.Util;
using Microsoft.Data.SqlClient;
using NLog;

namespace ssoproxymgr.Repository;

public sealed class SqlConnectionFactory
{
    private readonly IConfiguration _configuration;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public SqlConnectionFactory(IConfiguration configuration)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
    }

    public DbConnection CreateConnection(string? connectionName = null)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.SqlConnectionFactory.CreateConnection");
        _logger.Trace(profiler.StartLog("params: connectionName={ConnectionName}"), connectionName);

        try
        {
            var effectiveName = string.IsNullOrWhiteSpace(connectionName) ? "MSSQL" : connectionName;
            var connectionString = _configuration.GetConnectionString(effectiveName);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException($"Connection string '{effectiveName}' was not found.");
            }

            var providerName = _configuration[$"ConnectionStrings:{effectiveName}:Provider"] ?? "mssql";
            DbConnection connection = providerName.ToLowerInvariant() switch
            {
                "mssql" or "sqlserver" or "system.data.sqlclient" => new SqlConnection(connectionString),
                _ => throw new NotSupportedException($"Database provider '{providerName}' is not supported.")
            };

            _logger.Info(profiler.StopLog("params: connectionName={ConnectionName}, result=DbConnection(type={ConnectionType}, database={Database})"), connectionName, connection.GetType().Name, connection.Database);
            return connection;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: connectionName={ConnectionName}, error={Error}"), connectionName, ex.Message);
            throw;
        }
    }
}
