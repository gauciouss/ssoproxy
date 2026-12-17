using System.Text.Json;
using gd.Core;
using Microsoft.Extensions.Configuration;
using ssoproxy.Models;
using ssoproxy.Proxy;
using ssoproxy.Repository.Proxy;
using ssoproxy.Repository.Redis;
using ssoproxy.Services.Proxy;
using Xunit;

namespace ssoproxy.Tests;

public class ReverseProxyConfigServiceTests
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task InitializeFromDatabaseAsync_LoadsFromDb_SavesToRedis_AndUpdatesYarpProvider()
    {
        var dao = new FakeReverseProxyConfigDao
        {
            Routes =
            [
                new ReverseProxyRouteRecord("test1-route", "target-web1", 100, "/{**catch-all}", "test1.gd.com", true)
            ],
            Destinations =
            [
                new ReverseProxyDestinationRecord("target-web1", "destination1", "http://sso-poc-target-web1/", true)
            ]
        };
        var redis = new FakeRedisDatabase();
        var provider = new DynamicProxyConfigProvider();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ReverseProxyCache:RedisKey"] = "ssoproxy:reverseproxy:config",
                ["ReverseProxyCache:ExpiryMinutes"] = "60"
            })
            .Build();

        var service = new ReverseProxyConfigService(dao, redis, provider, configuration);

        var result = await service.InitializeFromDatabaseAsync();

        Assert.NotNull(result);
        Assert.Single(result.Routes);
        Assert.Single(result.Clusters);

        // 驗證已更新 YARP 執行期設定
        var yarpConfig = provider.GetConfig();
        Assert.Single(yarpConfig.Routes);
        Assert.Equal("test1-route", yarpConfig.Routes[0].RouteId);
        Assert.Single(yarpConfig.Clusters);
        Assert.Equal("target-web1", yarpConfig.Clusters[0].ClusterId);

        // 驗證已同步寫入 Redis
        Assert.True(redis.Store.TryGetValue("ssoproxy:reverseproxy:config", out var cachedJson));
        Assert.Equal(TimeSpan.FromMinutes(60), redis.LastExpiry);

        var snapshot = JsonSerializer.Deserialize<ReverseProxyCacheSnapshot>(cachedJson, SerializerOptions);
        Assert.NotNull(snapshot);
        Assert.Single(snapshot.Routes);
        Assert.Equal("test1-route", snapshot.Routes[0].RouteName);
        Assert.Single(snapshot.Destinations);
        Assert.Equal("http://sso-poc-target-web1/", snapshot.Destinations[0].Address);
    }

    [Fact]
    public async Task InitializeFromDatabaseAsync_WhenDbFails_FallsBackToRedisCache()
    {
        var dao = new FakeReverseProxyConfigDao
        {
            ThrowOnRead = true
        };
        var redis = new FakeRedisDatabase();
        var cachedSnapshot = new ReverseProxyCacheSnapshot
        {
            Routes =
            [
                new ReverseProxyRouteRecord("test2-route", "target-web2", 100, "/{**catch-all}", "test2.gd.com", true)
            ],
            Destinations =
            [
                new ReverseProxyDestinationRecord("target-web2", "destination1", "http://sso-poc-target-web2/", true)
            ]
        };
        redis.Store[ReverseProxyConfigService.DefaultRedisConfigKey] = JsonSerializer.Serialize(cachedSnapshot, SerializerOptions);

        var provider = new DynamicProxyConfigProvider();
        var configuration = new ConfigurationBuilder().Build();
        var service = new ReverseProxyConfigService(dao, redis, provider, configuration);

        var result = await service.InitializeFromDatabaseAsync();

        Assert.NotNull(result);
        Assert.Single(result.Routes);
        Assert.Equal("test2-route", result.Routes[0].RouteId);

        var yarpConfig = provider.GetConfig();
        Assert.Single(yarpConfig.Routes);
        Assert.Equal("test2-route", yarpConfig.Routes[0].RouteId);
        Assert.Single(yarpConfig.Clusters);
        Assert.Equal("target-web2", yarpConfig.Clusters[0].ClusterId);
    }

    [Fact]
    public async Task InitializeFromDatabaseAsync_WhenRedisWriteFails_StillUpdatesYarpProvider()
    {
        var dao = new FakeReverseProxyConfigDao
        {
            Routes =
            [
                new ReverseProxyRouteRecord("test1-route", "target-web1", 100, "/{**catch-all}", "test1.gd.com", true)
            ],
            Destinations =
            [
                new ReverseProxyDestinationRecord("target-web1", "destination1", "http://sso-poc-target-web1/", true)
            ]
        };
        var redis = new FakeRedisDatabase
        {
            ThrowOnWrite = true
        };
        var provider = new DynamicProxyConfigProvider();
        var configuration = new ConfigurationBuilder().Build();
        var service = new ReverseProxyConfigService(dao, redis, provider, configuration);

        var result = await service.InitializeFromDatabaseAsync();

        Assert.NotNull(result);
        var yarpConfig = provider.GetConfig();
        Assert.Single(yarpConfig.Routes);
        Assert.Equal("test1-route", yarpConfig.Routes[0].RouteId);
    }

    [Fact]
    public async Task InitializeFromDatabaseAsync_WhenBothDbAndRedisFail_ThrowsGDException()
    {
        var dao = new FakeReverseProxyConfigDao
        {
            ThrowOnRead = true
        };
        var redis = new FakeRedisDatabase();
        var provider = new DynamicProxyConfigProvider();
        var configuration = new ConfigurationBuilder().Build();
        var service = new ReverseProxyConfigService(dao, redis, provider, configuration);

        var ex = await Assert.ThrowsAsync<GDException>(() => service.InitializeFromDatabaseAsync());
        Assert.Equal(GDExCode.InternalServerError.Code, ex.ErrorCode);
    }

    [Fact]
    public async Task InitializeFromDatabaseAsync_PreservesAuthPolicyFieldsInRedisAndDefaultsLegacySnapshotToRequireTokenTrue()
    {
        var dao = new FakeReverseProxyConfigDao
        {
            Routes =
            [
                new ReverseProxyRouteRecord("public-route", "target-web1", 10, "/{**catch-all}", "public.gd.com", true, false, "^/open/.*$")
            ],
            Destinations =
            [
                new ReverseProxyDestinationRecord("target-web1", "destination1", "http://sso-poc-target-web1/", true)
            ]
        };
        var redis = new FakeRedisDatabase();
        var provider = new DynamicProxyConfigProvider();
        var configuration = new ConfigurationBuilder().Build();
        var service = new ReverseProxyConfigService(dao, redis, provider, configuration);

        await service.InitializeFromDatabaseAsync();

        var cachedJson = redis.Store[ReverseProxyConfigService.DefaultRedisConfigKey];
        var snapshot = JsonSerializer.Deserialize<ReverseProxyCacheSnapshot>(cachedJson, SerializerOptions);
        Assert.NotNull(snapshot);
        Assert.False(snapshot!.Routes[0].RequireToken);
        Assert.Equal("^/open/.*$", snapshot.Routes[0].BypassPathPatterns);

        // 模擬舊版 Redis 快照（不含 requireToken 與 bypassPathPatterns）
        const string legacyJson = """
            {
              "routes": [
                {
                  "routeName": "legacy-route",
                  "clusterId": "target-web1",
                  "order": 100,
                  "matchPath": "/{**catch-all}",
                  "matchHosts": "legacy.gd.com",
                  "isEnabled": true
                }
              ],
              "destinations": [
                {
                  "clusterId": "target-web1",
                  "destinationName": "destination1",
                  "address": "http://sso-poc-target-web1/",
                  "isEnabled": true
                }
              ]
            }
            """;
        var legacyDao = new FakeReverseProxyConfigDao { ThrowOnRead = true };
        var legacyRedis = new FakeRedisDatabase();
        legacyRedis.Store[ReverseProxyConfigService.DefaultRedisConfigKey] = legacyJson;
        var legacyProvider = new DynamicProxyConfigProvider();
        var legacyService = new ReverseProxyConfigService(legacyDao, legacyRedis, legacyProvider, configuration);

        var fallbackConfig = await legacyService.InitializeFromDatabaseAsync();
        Assert.NotNull(fallbackConfig);
        Assert.Equal("True", fallbackConfig!.Routes[0].Metadata![ReverseProxySqlConfigLoader.RequireTokenMetadataKey]);
    }

    private sealed class FakeReverseProxyConfigDao : IReverseProxyConfigDao
    {
        public List<ReverseProxyRouteRecord> Routes { get; set; } = new();

        public List<ReverseProxyDestinationRecord> Destinations { get; set; } = new();

        public bool ThrowOnRead { get; set; }

        public Task<List<ReverseProxyClusterRecord>> GetClustersAsync(bool includeDisabled = false)
            => Task.FromResult(new List<ReverseProxyClusterRecord>());

        public Task<ReverseProxyClusterRecord?> GetClusterAsync(string clusterId, bool includeDisabled = false)
            => Task.FromResult<ReverseProxyClusterRecord?>(null);

        public Task<int> SaveClusterAsync(ReverseProxyClusterRecord cluster)
            => Task.FromResult(1);

        public Task<int> DeleteClusterAsync(string clusterId)
            => Task.FromResult(1);

        public Task<List<ReverseProxyRouteRecord>> GetRoutesAsync(bool includeDisabled = false)
        {
            if (ThrowOnRead)
            {
                throw new InvalidOperationException("Simulated DB read error.");
            }

            return Task.FromResult(Routes);
        }

        public Task<ReverseProxyRouteRecord?> GetRouteAsync(string routeName, bool includeDisabled = false)
            => Task.FromResult<ReverseProxyRouteRecord?>(null);

        public Task<int> SaveRouteAsync(ReverseProxyRouteRecord route)
            => Task.FromResult(1);

        public Task<int> DeleteRouteAsync(string routeName)
            => Task.FromResult(1);

        public Task<List<ReverseProxyDestinationRecord>> GetDestinationsAsync(string? clusterId = null, bool includeDisabled = false)
        {
            if (ThrowOnRead)
            {
                throw new InvalidOperationException("Simulated DB read error.");
            }

            return Task.FromResult(Destinations);
        }

        public Task<ReverseProxyDestinationRecord?> GetDestinationAsync(string clusterId, string destinationName, bool includeDisabled = false)
            => Task.FromResult<ReverseProxyDestinationRecord?>(null);

        public Task<int> SaveDestinationAsync(ReverseProxyDestinationRecord destination)
            => Task.FromResult(1);

        public Task<int> DeleteDestinationAsync(string clusterId, string destinationName)
            => Task.FromResult(1);
    }

    private sealed class FakeRedisDatabase : IRedisDatabase
    {
        public Dictionary<string, string> Store { get; } = new(StringComparer.Ordinal);

        public TimeSpan? LastExpiry { get; private set; }

        public bool ThrowOnWrite { get; set; }

        public Task<string?> GetStringAsync(string key)
        {
            Store.TryGetValue(key, out var value);
            return Task.FromResult(value);
        }

        public Task<string?> GetDeleteStringAsync(string key)
        {
            return Task.FromResult(Store.Remove(key, out var value) ? value : null);
        }

        public Task SetStringAsync(string key, string value, TimeSpan? expiry = null)
        {
            if (ThrowOnWrite)
            {
                throw new InvalidOperationException("Simulated Redis write error.");
            }

            Store[key] = value;
            LastExpiry = expiry;
            return Task.CompletedTask;
        }

        public Task<bool> RemoveAsync(string key)
            => Task.FromResult(Store.Remove(key));

        public Task<TimeSpan?> GetTimeToLiveAsync(string key)
            => Task.FromResult<TimeSpan?>(Store.ContainsKey(key) ? LastExpiry : null);

        public Task<bool> KeyExpireAsync(string key, TimeSpan expiry)
        {
            if (Store.ContainsKey(key))
            {
                LastExpiry = expiry;
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        public Task<bool> KeyExistsAsync(string key)
            => Task.FromResult(Store.ContainsKey(key));

        public Task SetAddAsync(string key, string value, TimeSpan? expiry = null)
            => Task.CompletedTask;

        public Task<bool> SetRemoveAsync(string key, string value)
            => Task.FromResult(false);

        public Task<string[]> SetMembersAsync(string key)
            => Task.FromResult(Array.Empty<string>());

        public Task SortedSetAddAsync(string key, string member, double score)
            => Task.CompletedTask;

        public Task<double?> SortedSetScoreAsync(string key, string member)
            => Task.FromResult<double?>(null);

        public Task<bool> SortedSetRemoveAsync(string key, string member)
            => Task.FromResult(false);

        public Task<long> SortedSetRemoveRangeByScoreAsync(string key, double start, double stop)
            => Task.FromResult(0L);

        public Task<string[]> SortedSetRangeByScoreDescendingAsync(
            string key,
            double minScore = double.NegativeInfinity,
            double maxScore = double.PositiveInfinity)
            => Task.FromResult(Array.Empty<string>());
    }
}
