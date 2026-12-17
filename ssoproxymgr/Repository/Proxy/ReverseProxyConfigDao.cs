using System.Data.Common;
using gd.Util;
using NLog;
using ssoproxymgr.Repository;

namespace ssoproxymgr.Repository.Proxy;

public sealed class ReverseProxyConfigDao : IReverseProxyConfigDao
{
    private readonly SqlConnectionFactory _connectionFactory;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public ReverseProxyConfigDao(SqlConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    /// <summary>
    /// 獲取集群設定
    /// </summary>
    /// <param name="includeDisabled"></param>
    /// <returns></returns>
    public async Task<List<ReverseProxyClusterRecord>> GetClustersAsync(bool includeDisabled = false)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.Proxy.ReverseProxyConfigDao.GetClustersAsync");
        _logger.Trace(profiler.StartLog("params: includeDisabled={IncludeDisabled}"), includeDisabled);

        try
        {
            var result = await QueryListAsync(
                """
                SELECT cluster_id, cluster_name, is_enabled
                FROM dbo.proxy_cluster
                WHERE (@includeDisabled = 1 OR is_enabled = 1)
                ORDER BY cluster_name, cluster_id;
                """,
                reader => new ReverseProxyClusterRecord(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.GetBoolean(2)),
                new { includeDisabled = includeDisabled ? 1 : 0 });

            _logger.Info(profiler.StopLog("params: includeDisabled={IncludeDisabled}, result={@Result}"), includeDisabled, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: includeDisabled={IncludeDisabled}, error={Error}"), includeDisabled, ex.Message);
            throw;
        }
    }

    public async Task<List<ReverseProxyRouteRecord>> GetRoutesAsync(bool includeDisabled = false)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.Proxy.ReverseProxyConfigDao.GetRoutesAsync");
        _logger.Trace(profiler.StartLog("params: includeDisabled={IncludeDisabled}"), includeDisabled);

        try
        {
            var result = await QueryListAsync(
                """
                SELECT route_name, cluster_id, route_order, match_path, match_hosts, is_enabled, require_token, bypass_path_patterns
                FROM dbo.proxy_route
                WHERE (@includeDisabled = 1 OR is_enabled = 1)
                ORDER BY route_order, route_name;
                """,
                reader => new ReverseProxyRouteRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetBoolean(5),
                    reader.GetBoolean(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7)),
                new { includeDisabled = includeDisabled ? 1 : 0 });

            _logger.Info(profiler.StopLog("params: includeDisabled={IncludeDisabled}, result={@Result}"), includeDisabled, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: includeDisabled={IncludeDisabled}, error={Error}"), includeDisabled, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// 獲取目標設定
    /// </summary>
    /// <param name="includeDisabled"></param>
    /// <returns></returns>
    public async Task<List<ReverseProxyDestinationRecord>> GetDestinationsAsync(bool includeDisabled = false)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.Proxy.ReverseProxyConfigDao.GetDestinationsAsync");
        _logger.Trace(profiler.StartLog("params: includeDisabled={IncludeDisabled}"), includeDisabled);

        try
        {
            var result = await QueryListAsync(
                """
                SELECT cluster_id, destination_name, destination_address, is_enabled
                FROM dbo.proxy_destination
                WHERE (@includeDisabled = 1 OR is_enabled = 1)
                ORDER BY cluster_id, destination_name;
                """,
                reader => new ReverseProxyDestinationRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetBoolean(3)),
                new { includeDisabled = includeDisabled ? 1 : 0 });

            _logger.Info(profiler.StopLog("params: includeDisabled={IncludeDisabled}, result={@Result}"), includeDisabled, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: includeDisabled={IncludeDisabled}, error={Error}"), includeDisabled, ex.Message);
            throw;
        }
    }

    public async Task<int> SaveClusterAsync(ReverseProxyClusterRecord cluster)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.Proxy.ReverseProxyConfigDao.SaveClusterAsync");
        _logger.Trace(profiler.StartLog("params: cluster={@Cluster}"), cluster);

        try
        {
            ArgumentNullException.ThrowIfNull(cluster);
            ArgumentException.ThrowIfNullOrWhiteSpace(cluster.ClusterId);

            var result = await ExecuteAsync(
                """
                IF EXISTS (SELECT 1 FROM dbo.proxy_cluster WHERE cluster_id = @clusterId)
                BEGIN
                    UPDATE dbo.proxy_cluster
                    SET cluster_name = @clusterName,
                        is_enabled = @isEnabled,
                        updated_at = SYSUTCDATETIME()
                    WHERE cluster_id = @clusterId;
                END
                ELSE
                BEGIN
                    INSERT INTO dbo.proxy_cluster (cluster_id, cluster_name, is_enabled)
                    VALUES (@clusterId, @clusterName, @isEnabled);
                END;
                """,
                new
                {
                    clusterId = cluster.ClusterId,
                    clusterName = (object?)cluster.ClusterName ?? DBNull.Value,
                    isEnabled = cluster.IsEnabled ? 1 : 0
                });

            _logger.Info(profiler.StopLog("params: cluster={@Cluster}, result={Result}"), cluster, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: cluster={@Cluster}, error={Error}"), cluster, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// 保存路由設定
    /// </summary>
    /// <param name="route"></param>
    /// <returns></returns>
    public async Task<int> SaveRouteAsync(ReverseProxyRouteRecord route)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.Proxy.ReverseProxyConfigDao.SaveRouteAsync");
        _logger.Trace(profiler.StartLog("params: route={@Route}"), route);

        try
        {
            ArgumentNullException.ThrowIfNull(route);
            ArgumentException.ThrowIfNullOrWhiteSpace(route.RouteName);
            ArgumentException.ThrowIfNullOrWhiteSpace(route.ClusterId);

            var result = await ExecuteAsync(
                """
                IF EXISTS (SELECT 1 FROM dbo.proxy_route WHERE route_name = @routeName)
                BEGIN
                    UPDATE dbo.proxy_route
                    SET cluster_id = @clusterId,
                        route_order = @routeOrder,
                        match_path = @matchPath,
                        match_hosts = @matchHosts,
                        is_enabled = @isEnabled,
                        require_token = @requireToken,
                        bypass_path_patterns = @bypassPathPatterns,
                        updated_at = SYSUTCDATETIME()
                    WHERE route_name = @routeName;
                END
                ELSE
                BEGIN
                    INSERT INTO dbo.proxy_route (route_name, cluster_id, route_order, match_path, match_hosts, is_enabled, require_token, bypass_path_patterns)
                    VALUES (@routeName, @clusterId, @routeOrder, @matchPath, @matchHosts, @isEnabled, @requireToken, @bypassPathPatterns);
                END;
                """,
                new
                {
                    routeName = route.RouteName,
                    clusterId = route.ClusterId,
                    routeOrder = route.Order,
                    matchPath = Util.IsEmpty(route.MatchPath) ? DBNull.Value : (object)route.MatchPath!,
                    matchHosts = Util.IsEmpty(route.MatchHosts) ? DBNull.Value : (object)route.MatchHosts!,
                    isEnabled = route.IsEnabled ? 1 : 0,
                    requireToken = route.RequireToken ? 1 : 0,
                    bypassPathPatterns = Util.IsEmpty(route.BypassPathPatterns) ? DBNull.Value : (object)route.BypassPathPatterns!.Trim()
                });

            _logger.Info(profiler.StopLog("params: route={@Route}, result={Result}"), route, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: route={@Route}, error={Error}"), route, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// 保存目標設定
    /// </summary>
    /// <param name="destination"></param>
    /// <returns></returns>
    public async Task<int> SaveDestinationAsync(ReverseProxyDestinationRecord destination)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.Proxy.ReverseProxyConfigDao.SaveDestinationAsync");
        _logger.Trace(profiler.StartLog("params: destination={@Destination}"), destination);

        try
        {
            ArgumentNullException.ThrowIfNull(destination);
            ArgumentException.ThrowIfNullOrWhiteSpace(destination.ClusterId);
            ArgumentException.ThrowIfNullOrWhiteSpace(destination.DestinationName);
            ArgumentException.ThrowIfNullOrWhiteSpace(destination.Address);

            var result = await ExecuteAsync(
                """
                IF EXISTS (SELECT 1 FROM dbo.proxy_destination
                           WHERE cluster_id = @clusterId AND destination_name = @destinationName)
                BEGIN
                    UPDATE dbo.proxy_destination
                    SET destination_address = @destinationAddress,
                        is_enabled = @isEnabled,
                        updated_at = SYSUTCDATETIME()
                    WHERE cluster_id = @clusterId AND destination_name = @destinationName;
                END
                ELSE
                BEGIN
                    INSERT INTO dbo.proxy_destination (cluster_id, destination_name, destination_address, is_enabled)
                    VALUES (@clusterId, @destinationName, @destinationAddress, @isEnabled);
                END;
                """,
                new
                {
                    clusterId = destination.ClusterId,
                    destinationName = destination.DestinationName,
                    destinationAddress = destination.Address,
                    isEnabled = destination.IsEnabled ? 1 : 0
                });

            _logger.Info(profiler.StopLog("params: destination={@Destination}, result={Result}"), destination, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: destination={@Destination}, error={Error}"), destination, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// 執行查詢並返回結果列表
    /// </summary>
    /// <param name="sql"></param>
    /// <param name="projector"></param>
    /// <param name="parameters"></param>
    /// <typeparam name="T"></typeparam>
    /// <returns></returns>
    private async Task<List<T>> QueryListAsync<T>(string sql, Func<DbDataReader, T> projector, object parameters)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.Proxy.ReverseProxyConfigDao.QueryListAsync");
        _logger.Trace(profiler.StartLog("params: sql={Sql}, parameters={@Parameters}"), sql, parameters);

        try
        {
            await using var connection = _connectionFactory.CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            AddParameters(command, parameters);

            await using var reader = await command.ExecuteReaderAsync();
            var results = new List<T>();
            while (await reader.ReadAsync())
            {
                results.Add(projector(reader));
            }

            _logger.Info(profiler.StopLog("params: sql={Sql}, parameters={@Parameters}, resultCount={ResultCount}, result={@Result}"), sql, parameters, results.Count, results);
            return results;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: sql={Sql}, parameters={@Parameters}, error={Error}"), sql, parameters, ex.Message);
            throw;
        }
    }

    private async Task<int> ExecuteAsync(string sql, object parameters)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.Proxy.ReverseProxyConfigDao.ExecuteAsync");
        _logger.Trace(profiler.StartLog("params: sql={Sql}, parameters={@Parameters}"), sql, parameters);

        try
        {
            await using var connection = _connectionFactory.CreateConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            AddParameters(command, parameters);
            var result = await command.ExecuteNonQueryAsync();
            _logger.Info(profiler.StopLog("params: sql={Sql}, parameters={@Parameters}, result={Result}"), sql, parameters, result);
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: sql={Sql}, parameters={@Parameters}, error={Error}"), sql, parameters, ex.Message);
            throw;
        }
    }

    private static void AddParameters(DbCommand command, object parameters)
    {
        var profiler = new Profiler("ssoproxymgr.Repository.Proxy.ReverseProxyConfigDao.AddParameters");
        var commandText = command?.CommandText;
        _logger.Trace(profiler.StartLog("params: commandText={CommandText}, parameters={@Parameters}"), commandText, parameters);

        try
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(parameters);

            foreach (var property in parameters.GetType().GetProperties())
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = $"@{property.Name}";
                parameter.Value = property.GetValue(parameters) ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }

            _logger.Info(profiler.StopLog("params: commandText={CommandText}, parameters={@Parameters}, result=ParameterCount({Count})"), commandText, parameters, command.Parameters.Count);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: commandText={CommandText}, parameters={@Parameters}, error={Error}"), commandText, parameters, ex.Message);
            throw;
        }
    }
}
