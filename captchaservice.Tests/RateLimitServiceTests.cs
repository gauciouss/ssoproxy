using captchaservice.Core;
using captchaservice.Models;
using captchaservice.Repository.Redis;
using captchaservice.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace captchaservice.Tests;

public sealed class RateLimitServiceTests
{
    private static AppRegistryService CreateRegistry(int ipLimit = 2, int appLimit = 3)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CaptchaService:RateLimit:WindowSeconds"] = "60",
                ["CaptchaService:RateLimit:IpLimitPerWindow"] = ipLimit.ToString(),
                ["CaptchaService:Apps:0:AppId"] = "ssoproxy",
                ["CaptchaService:Apps:0:Enabled"] = "true",
                ["CaptchaService:Apps:0:DefaultScene"] = "login",
                ["CaptchaService:Apps:0:AllowedScenes:0"] = "login",
                ["CaptchaService:Apps:0:AppLimitPerWindow"] = appLimit.ToString()
            })
            .Build();

        return new AppRegistryService(config);
    }

    [Fact]
    public async Task TC15_ExceedsIpLimit_ThrowsRateLimitExceededWithRetryAfter()
    {
        var registry = CreateRegistry(ipLimit: 2, appLimit: 100);
        var resolved = registry.ResolveAppAndScene("ssoproxy", "login");
        var repo = new InMemoryRateLimitRepository(retryAfterSeconds: 42);
        var service = new RateLimitService(repo, registry);

        await service.EnsureWithinLimitAsync("198.51.100.7", resolved.NormalizedAppId, resolved.AppConfig);
        await service.EnsureWithinLimitAsync("198.51.100.7", resolved.NormalizedAppId, resolved.AppConfig);

        var ex = await Assert.ThrowsAsync<RateLimitExceededException>(() =>
            service.EnsureWithinLimitAsync("198.51.100.7", resolved.NormalizedAppId, resolved.AppConfig));

        Assert.Equal(CaptchaExCode.RateLimitExceeded.Code, ex.ErrorCode);
        Assert.Equal(42, ex.RetryAfterSeconds);
    }

    [Fact]
    public async Task TC15_ExceedsAppLimitAcrossDistinctIps_ThrowsRateLimitExceeded()
    {
        var registry = CreateRegistry(ipLimit: 100, appLimit: 2);
        var resolved = registry.ResolveAppAndScene("ssoproxy", "login");
        var repo = new InMemoryRateLimitRepository(retryAfterSeconds: 25);
        var service = new RateLimitService(repo, registry);

        await service.EnsureWithinLimitAsync("198.51.100.1", resolved.NormalizedAppId, resolved.AppConfig);
        await service.EnsureWithinLimitAsync("198.51.100.2", resolved.NormalizedAppId, resolved.AppConfig);

        var ex = await Assert.ThrowsAsync<RateLimitExceededException>(() =>
            service.EnsureWithinLimitAsync("198.51.100.3", resolved.NormalizedAppId, resolved.AppConfig));

        Assert.Equal(CaptchaExCode.RateLimitExceeded.Code, ex.ErrorCode);
        Assert.Equal(25, ex.RetryAfterSeconds);
    }

    private sealed class InMemoryRateLimitRepository : IRateLimitRepository
    {
        private readonly Dictionary<string, long> _counts = new(StringComparer.Ordinal);
        private readonly int _retryAfterSeconds;

        public InMemoryRateLimitRepository(int retryAfterSeconds)
        {
            _retryAfterSeconds = retryAfterSeconds;
        }

        public Task<RateLimitCheckResult> IncrementAsync(string key, int windowSeconds, CancellationToken ct = default)
        {
            _counts.TryGetValue(key, out var current);
            current++;
            _counts[key] = current;
            return Task.FromResult(new RateLimitCheckResult(current, _retryAfterSeconds));
        }
    }
}
