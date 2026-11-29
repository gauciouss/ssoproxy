using System.Text.Json;
using gd.Core;
using gd.Util;
using NLog;
using ssoproxy.Models;
using ssoproxy.Proxy;
using ssoproxy.Repository.Proxy;
using ssoproxy.Repository.Redis;

namespace ssoproxy.Services.Proxy;

/// <summary>
/// 從資料庫載入 YARP 反向代理設定、儲存至 Redis 快取，並更新 DynamicProxyConfigProvider。
/// </summary>
public sealed class ReverseProxyConfigService : IReverseProxyConfigService
{
    public const string DefaultRedisConfigKey = "ssoproxy:reverseproxy:config";
    private const int DefaultExpiryMinutes = 1440;

    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IReverseProxyConfigDao _configDao;
    private readonly IRedisDatabase _redisDatabase;
    private readonly DynamicProxyConfigProvider _proxyConfigProvider;
    private readonly string _redisConfigKey;
    private readonly TimeSpan? _cacheExpiry;

    public ReverseProxyConfigService(
        IReverseProxyConfigDao configDao,
        IRedisDatabase redisDatabase,
        DynamicProxyConfigProvider proxyConfigProvider,
        IConfiguration configuration)
    {
        _configDao = configDao ?? throw new ArgumentNullException(nameof(configDao));
        _redisDatabase = redisDatabase ?? throw new ArgumentNullException(nameof(redisDatabase));
        _proxyConfigProvider = proxyConfigProvider ?? throw new ArgumentNullException(nameof(proxyConfigProvider));

        var configuredKey = configuration["ReverseProxyCache:RedisKey"];
        _redisConfigKey = Util.IsEmpty(configuredKey) ? DefaultRedisConfigKey : configuredKey!.Trim();

        var expiryMinutes = configuration.GetValue<int?>("ReverseProxyCache:ExpiryMinutes") ?? DefaultExpiryMinutes;
        _cacheExpiry = expiryMinutes > 0 ? TimeSpan.FromMinutes(expiryMinutes) : null;
    }

    public async Task<ReverseProxyRuntimeConfig?> InitializeFromDatabaseAsync(CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(ReverseProxyConfigService));
        var inputParams = new { Method = nameof(InitializeFromDatabaseAsync), RedisKey = _redisConfigKey };
        _logger.Info(profiler.StartLog("Initializing YARP reverse proxy config from DB. Input: {@Input}"), inputParams);

        try
        {
            ct.ThrowIfCancellationRequested();

            var routes = await _configDao.GetRoutesAsync(includeDisabled: false);
            var destinations = await _configDao.GetDestinationsAsync(includeDisabled: false);

            var snapshot = new ReverseProxyCacheSnapshot
            {
                Routes = routes,
                Destinations = destinations,
                UpdatedAt = DateTimeOffset.UtcNow
            };

            await SaveSnapshotToRedisAsync(snapshot);

            var runtimeConfig = ApplySnapshot(snapshot);
            _logger.Info(
                profiler.StopLog("Initialized YARP reverse proxy config from DB and cached to Redis. Input: {@Input}, RouteCount: {RouteCount}, ClusterCount: {ClusterCount}"),
                inputParams,
                runtimeConfig?.Routes.Count ?? 0,
                runtimeConfig?.Clusters.Count ?? 0);

            return runtimeConfig;
        }
        catch (OperationCanceledException ex)
        {
            _logger.Error(ex, profiler.StopLog("Initialization cancelled. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.Timeout, ex);
        }
        catch (Exception dbEx)
        {
            _logger.Warn(dbEx, "Unable to load YARP reverse proxy config from DB; attempting fallback from Redis key {RedisKey}.", _redisConfigKey);

            var cachedConfig = await TryLoadFromRedisAsync();
            if (cachedConfig is not null)
            {
                _logger.Info(
                    profiler.StopLog("Initialized YARP reverse proxy config from Redis fallback. Input: {@Input}, RouteCount: {RouteCount}, ClusterCount: {ClusterCount}"),
                    inputParams,
                    cachedConfig.Routes.Count,
                    cachedConfig.Clusters.Count);
                return cachedConfig;
            }

            _logger.Error(dbEx, profiler.StopLog("Failed to initialize YARP reverse proxy config from both DB and Redis. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.InternalServerError, dbEx);
        }
    }

    private async Task SaveSnapshotToRedisAsync(ReverseProxyCacheSnapshot snapshot)
    {
        var profiler = new Profiler(nameof(ReverseProxyConfigService));
        var inputParams = new
        {
            Method = nameof(SaveSnapshotToRedisAsync),
            RedisKey = _redisConfigKey,
            RouteCount = snapshot.Routes.Count,
            DestinationCount = snapshot.Destinations.Count
        };
        _logger.Trace(profiler.StartLog("Saving YARP reverse proxy config snapshot to Redis. Input: {@Input}"), inputParams);

        try
        {
            var payload = JsonSerializer.Serialize(snapshot, SerializerOptions);
            await _redisDatabase.SetStringAsync(_redisConfigKey, payload, _cacheExpiry);
            _logger.Info(profiler.StopLog("Saved YARP reverse proxy config snapshot to Redis. Input: {@Input}"), inputParams);
        }
        catch (Exception ex)
        {
            // Redis 寫入失敗不阻斷記憶體內 YARP 設定套用，記錄錯誤以利追蹤
            _logger.Error(ex, profiler.StopLog("Failed to save YARP reverse proxy config snapshot to Redis. Input: {@Input}"), inputParams);
        }
    }

    private async Task<ReverseProxyRuntimeConfig?> TryLoadFromRedisAsync()
    {
        var profiler = new Profiler(nameof(ReverseProxyConfigService));
        var inputParams = new { Method = nameof(TryLoadFromRedisAsync), RedisKey = _redisConfigKey };
        _logger.Trace(profiler.StartLog("Loading YARP reverse proxy config snapshot from Redis. Input: {@Input}"), inputParams);

        try
        {
            var payload = await _redisDatabase.GetStringAsync(_redisConfigKey);
            if (Util.IsEmpty(payload))
            {
                _logger.Warn(profiler.StopLog("Redis cache miss for YARP reverse proxy config. Input: {@Input}"), inputParams);
                return null;
            }

            var snapshot = JsonSerializer.Deserialize<ReverseProxyCacheSnapshot>(payload!, SerializerOptions);
            if (snapshot is null)
            {
                _logger.Warn(profiler.StopLog("Failed to deserialize YARP reverse proxy config from Redis. Input: {@Input}"), inputParams);
                return null;
            }

            var runtimeConfig = ApplySnapshot(snapshot);
            _logger.Info(
                profiler.StopLog("Loaded YARP reverse proxy config from Redis. Input: {@Input}, RouteCount: {RouteCount}, ClusterCount: {ClusterCount}"),
                inputParams,
                runtimeConfig?.Routes.Count ?? 0,
                runtimeConfig?.Clusters.Count ?? 0);
            return runtimeConfig;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to load YARP reverse proxy config from Redis. Input: {@Input}"), inputParams);
            return null;
        }
    }

    private ReverseProxyRuntimeConfig? ApplySnapshot(ReverseProxyCacheSnapshot snapshot)
    {
        if (Util.IsEmpty(snapshot.Routes) || Util.IsEmpty(snapshot.Destinations))
        {
            return null;
        }

        var runtimeConfig = ReverseProxySqlConfigLoader.BuildConfig(snapshot.Routes, snapshot.Destinations);
        if (runtimeConfig.Routes.Count > 0 && runtimeConfig.Clusters.Count > 0)
        {
            _proxyConfigProvider.Update(runtimeConfig.Routes, runtimeConfig.Clusters.Values.ToList());
            return runtimeConfig;
        }

        return null;
    }
}
