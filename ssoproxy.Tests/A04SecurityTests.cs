using gd.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using ssoproxy.Controllers;
using ssoproxy.Core;
using ssoproxy.Repository.Redis;
using ssoproxy.Services.Auth;
using Xunit;

namespace ssoproxy.Tests;

public class A04SecurityTests
{
    private static IConfiguration BuildConfiguration(Dictionary<string, string?>? overrides = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Jwe:Secret"] = "unit-test-256-bit-random-secret-key-0123456789",
            ["Jwe:TokenExpiryMinutes"] = "30",
            ["Security:CaptchaExpirySeconds"] = "180",
            ["Security:LoginLockout:MaxFailedAttempts"] = "3",
            ["Security:LoginLockout:LockoutMinutes"] = "15",
            ["Security:LoginLockout:FailureWindowMinutes"] = "15",
            ["ManagerAuth:Username"] = "admin",
            ["ManagerAuth:Password"] = "admin123"
        };

        if (overrides is not null)
        {
            foreach (var kv in overrides)
            {
                values[kv.Key] = kv.Value;
            }
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
    }

    [Fact]
    public async Task CaptchaService_GenerateAndValidate_SucceedsOnceAndRejectsReplay()
    {
        var redis = new TestRedisDatabase();
        var captchaService = new CaptchaService(redis, BuildConfiguration());

        var challenge = await captchaService.GenerateCaptchaAsync();

        Assert.False(string.IsNullOrWhiteSpace(challenge.CaptchaId));
        Assert.StartsWith("data:image/svg+xml;base64,", challenge.ImageDataUri, StringComparison.Ordinal);

        var storedCode = await redis.GetStringAsync($"{CaptchaService.CaptchaRedisKeyPrefix}{challenge.CaptchaId}");
        Assert.False(string.IsNullOrWhiteSpace(storedCode));
        Assert.Equal(4, storedCode!.Length);

        var firstAttempt = await captchaService.ValidateAndConsumeAsync(challenge.CaptchaId, storedCode.ToLowerInvariant());
        var replayAttempt = await captchaService.ValidateAndConsumeAsync(challenge.CaptchaId, storedCode);

        Assert.True(firstAttempt);
        Assert.False(replayAttempt);
    }

    [Fact]
    public async Task CaptchaService_WrongInput_FailsAndConsumesChallenge()
    {
        var redis = new TestRedisDatabase();
        var captchaService = new CaptchaService(redis, BuildConfiguration());

        var challenge = await captchaService.GenerateCaptchaAsync();
        var storedCode = await redis.GetStringAsync($"{CaptchaService.CaptchaRedisKeyPrefix}{challenge.CaptchaId}");

        var wrongAttempt = await captchaService.ValidateAndConsumeAsync(challenge.CaptchaId, "ZZZZ");
        var secondAttemptWithRealCode = await captchaService.ValidateAndConsumeAsync(challenge.CaptchaId, storedCode);

        Assert.False(wrongAttempt);
        Assert.False(secondAttemptWithRealCode);
    }

    [Fact]
    public async Task LoginService_AfterMaxFailedAttempts_LocksAccountAndRejectsEvenCorrectPassword()
    {
        var redis = new TestRedisDatabase();
        var config = BuildConfiguration(new Dictionary<string, string?> { ["mode"] = "dev" });
        var tokenService = new TokenService(redis, config);
        var loginService = new LoginService(tokenService, redis, config);

        var ex1 = await Assert.ThrowsAsync<GDException>(() => loginService.AuthenticateAsync("Y789000130", "wrong1"));
        Assert.Equal(SsoProxyCode.InvalidCredentials.Code, ex1.ErrorCode);

        var ex2 = await Assert.ThrowsAsync<GDException>(() => loginService.AuthenticateAsync("Y789000130", "wrong2"));
        Assert.Equal(SsoProxyCode.InvalidCredentials.Code, ex2.ErrorCode);

        // 第 3 次失敗觸發帳號鎖定
        var ex3 = await Assert.ThrowsAsync<GDException>(() => loginService.AuthenticateAsync("Y789000130", "wrong3"));
        Assert.Equal(SsoProxyCode.AccountLocked.Code, ex3.ErrorCode);

        // 鎖定期間即使輸入正確密碼也必須拒絕
        var lockedEx = await Assert.ThrowsAsync<GDException>(() => loginService.AuthenticateAsync("Y789000130", "0000"));
        Assert.Equal(SsoProxyCode.AccountLocked.Code, lockedEx.ErrorCode);
    }

    [Fact]
    public async Task LoginService_WhenModeIsDev_StoresConfiguredFakeUserProfileForIdno()
    {
        var redis = new TestRedisDatabase();
        var config = BuildConfiguration(new Dictionary<string, string?>
        {
            ["mode"] = "dev",
            ["fakeData:Y789000130"] = "[{\"ID\":\"Y789000130\"}]"
        });
        var tokenService = new TokenService(redis, config);
        var loginService = new LoginService(tokenService, redis, config);

        var result = await loginService.AuthenticateAsync("Y789000130", "0000");

        Assert.True(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.Token));

        var storedUserJson = await redis.GetStringAsync(result.Token!);
        Assert.Equal("[{\"ID\":\"Y789000130\"}]", storedUserJson);
    }

    [Fact]
    public async Task LoginService_WhenModeIsDevAndFakeDataMissing_ThrowsInvalidIdno()
    {
        var redis = new TestRedisDatabase();
        var config = BuildConfiguration(new Dictionary<string, string?>
        {
            ["mode"] = "dev"
        });
        var tokenService = new TokenService(redis, config);
        var loginService = new LoginService(tokenService, redis, config);

        var ex = await Assert.ThrowsAsync<GDException>(() => loginService.AuthenticateAsync("admin", "admin123"));
        Assert.Equal(SsoProxyCode.InvalidIdno.Code, ex.ErrorCode);
    }

    [Fact]
    public async Task LoginService_WhenModeIsNotDev_LeavesUserProfileEmptyForProductionTodo()
    {
        var redis = new TestRedisDatabase();
        var config = BuildConfiguration(new Dictionary<string, string?> { ["mode"] = "prod" });
        var tokenService = new TokenService(redis, config);
        var loginService = new LoginService(tokenService, redis, config);

        var result = await loginService.AuthenticateAsync("admin", "admin123");

        Assert.True(result.Success);
        var storedUserJson = await redis.GetStringAsync(result.Token!);
        Assert.Equal(string.Empty, storedUserJson);
    }

    [Fact]
    public void LoginEndpoints_ShouldApplyLoginRateLimitingPolicy()
    {
        var submitAttr = typeof(HomeController)
            .GetMethod(nameof(HomeController.SubmitSsoLogin))!
            .GetCustomAttributes(typeof(EnableRateLimitingAttribute), inherit: true)
            .OfType<EnableRateLimitingAttribute>()
            .FirstOrDefault();

        var captchaAttr = typeof(HomeController)
            .GetMethod(nameof(HomeController.GetCaptcha))!
            .GetCustomAttributes(typeof(EnableRateLimitingAttribute), inherit: true)
            .OfType<EnableRateLimitingAttribute>()
            .FirstOrDefault();

        var tokenAttr = typeof(AuthController)
            .GetMethod(nameof(AuthController.CreateToken))!
            .GetCustomAttributes(typeof(EnableRateLimitingAttribute), inherit: true)
            .OfType<EnableRateLimitingAttribute>()
            .FirstOrDefault();

        Assert.NotNull(submitAttr);
        Assert.Equal("login", submitAttr!.PolicyName);
        Assert.NotNull(captchaAttr);
        Assert.Equal("login", captchaAttr!.PolicyName);
        Assert.NotNull(tokenAttr);
        Assert.Equal("login", tokenAttr!.PolicyName);
    }

    [Fact]
    public void HomeController_Logout_ShouldBeAsyncTaskOfIActionResult()
    {
        var method = typeof(HomeController).GetMethod(nameof(HomeController.Logout));

        Assert.NotNull(method);
        Assert.Equal(typeof(Task<IActionResult>), method!.ReturnType);
    }

    [Fact]
    public async Task TokenService_GetOnlineIdnosAsync_UsesRedisZRevRangePaginationPushdown()
    {
        var redis = new TestRedisDatabase();
        var tokenService = new TokenService(redis, BuildConfiguration());

        for (var i = 1; i <= 105; i++)
        {
            var idno = $"U{i:D9}";
            var token = tokenService.GenerateJweToken(idno);
            await tokenService.AddTokenAsync(token, $"{{\"id\":\"{idno}\"}}", TimeSpan.FromMinutes(30));
        }

        var page2 = await tokenService.GetOnlineIdnosAsync(page: 2, pageSize: 100);

        Assert.Equal(105, page2.TotalCount);
        Assert.Equal(5, page2.Items.Count);
        Assert.Equal((100L, 199L), redis.LastZRevRangeBounds);
        Assert.Equal(0, redis.ZRevRangeByScoreCallCount);
    }

    private sealed class TestRedisDatabase : IRedisDatabase
    {
        private readonly Dictionary<string, (string Value, DateTimeOffset? ExpiresAtUtc)> _strings = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _sets = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, double>> _sortedSets = new(StringComparer.Ordinal);

        public (long Start, long Stop)? LastZRevRangeBounds { get; private set; }

        public int ZRevRangeByScoreCallCount { get; private set; }

        public Task<string?> GetStringAsync(string key)
        {
            if (_strings.TryGetValue(key, out var entry) &&
                (!entry.ExpiresAtUtc.HasValue || entry.ExpiresAtUtc.Value > DateTimeOffset.UtcNow))
            {
                return Task.FromResult<string?>(entry.Value);
            }

            return Task.FromResult<string?>(null);
        }

        public Task SetStringAsync(string key, string value, TimeSpan? expiry = null)
        {
            DateTimeOffset? expiresAt = expiry.HasValue ? DateTimeOffset.UtcNow.Add(expiry.Value) : null;
            _strings[key] = (value, expiresAt);
            return Task.CompletedTask;
        }

        public Task<bool> RemoveAsync(string key)
        {
            var removed = _strings.Remove(key) | _sets.Remove(key) | _sortedSets.Remove(key);
            return Task.FromResult(removed);
        }

        public Task<long> IncrementAsync(string key, TimeSpan? expiry = null)
        {
            long current = 0;
            if (_strings.TryGetValue(key, out var entry) &&
                (!entry.ExpiresAtUtc.HasValue || entry.ExpiresAtUtc.Value > DateTimeOffset.UtcNow) &&
                long.TryParse(entry.Value, out var parsed))
            {
                current = parsed;
            }

            var next = current + 1;
            DateTimeOffset? expiresAt = expiry.HasValue ? DateTimeOffset.UtcNow.Add(expiry.Value) : null;
            _strings[key] = (next.ToString(), expiresAt);
            return Task.FromResult(next);
        }

        public Task<TimeSpan?> GetTimeToLiveAsync(string key)
        {
            if (_strings.TryGetValue(key, out var entry) && entry.ExpiresAtUtc.HasValue)
            {
                var remaining = entry.ExpiresAtUtc.Value - DateTimeOffset.UtcNow;
                if (remaining > TimeSpan.Zero)
                {
                    return Task.FromResult<TimeSpan?>(remaining);
                }
            }

            return Task.FromResult<TimeSpan?>(null);
        }

        public Task<bool> KeyExistsAsync(string key)
        {
            if (_strings.TryGetValue(key, out var entry))
            {
                return Task.FromResult(!entry.ExpiresAtUtc.HasValue || entry.ExpiresAtUtc.Value > DateTimeOffset.UtcNow);
            }

            return Task.FromResult(_sets.ContainsKey(key) || _sortedSets.ContainsKey(key));
        }

        public Task SetAddAsync(string key, string value, TimeSpan? expiry = null)
        {
            if (!_sets.TryGetValue(key, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                _sets[key] = set;
            }

            set.Add(value);
            return Task.CompletedTask;
        }

        public Task<bool> SetRemoveAsync(string key, string value)
        {
            return Task.FromResult(_sets.TryGetValue(key, out var set) && set.Remove(value));
        }

        public Task<string[]> SetMembersAsync(string key)
        {
            return Task.FromResult(_sets.TryGetValue(key, out var set) ? set.ToArray() : Array.Empty<string>());
        }

        public Task SortedSetAddAsync(string key, string member, double score)
        {
            if (!_sortedSets.TryGetValue(key, out var zset))
            {
                zset = new Dictionary<string, double>(StringComparer.Ordinal);
                _sortedSets[key] = zset;
            }

            zset[member] = score;
            return Task.CompletedTask;
        }

        public Task<double?> SortedSetScoreAsync(string key, string member)
        {
            if (_sortedSets.TryGetValue(key, out var zset) && zset.TryGetValue(member, out var score))
            {
                return Task.FromResult<double?>(score);
            }

            return Task.FromResult<double?>(null);
        }

        public Task<bool> SortedSetRemoveAsync(string key, string member)
        {
            return Task.FromResult(_sortedSets.TryGetValue(key, out var zset) && zset.Remove(member));
        }

        public Task<long> SortedSetRemoveRangeByScoreAsync(string key, double start, double stop)
        {
            if (!_sortedSets.TryGetValue(key, out var zset))
            {
                return Task.FromResult(0L);
            }

            var toRemove = zset.Where(kv => kv.Value >= start && kv.Value <= stop).Select(kv => kv.Key).ToList();
            foreach (var member in toRemove)
            {
                zset.Remove(member);
            }

            return Task.FromResult((long)toRemove.Count);
        }

        public Task<string[]> SortedSetRangeByScoreDescendingAsync(
            string key,
            double minScore = double.NegativeInfinity,
            double maxScore = double.PositiveInfinity)
        {
            ZRevRangeByScoreCallCount++;
            if (!_sortedSets.TryGetValue(key, out var zset))
            {
                return Task.FromResult(Array.Empty<string>());
            }

            return Task.FromResult(zset
                .Where(kv => kv.Value >= minScore && kv.Value <= maxScore)
                .OrderByDescending(kv => kv.Value)
                .Select(kv => kv.Key)
                .ToArray());
        }

        public Task<long> SortedSetLengthAsync(string key)
        {
            return Task.FromResult(_sortedSets.TryGetValue(key, out var zset) ? (long)zset.Count : 0L);
        }

        public Task<string[]> SortedSetRangeByRankDescendingAsync(string key, long start = 0, long stop = -1)
        {
            LastZRevRangeBounds = (start, stop);
            if (!_sortedSets.TryGetValue(key, out var zset))
            {
                return Task.FromResult(Array.Empty<string>());
            }

            var ordered = zset
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key)
                .ToList();

            if (ordered.Count == 0 || start >= ordered.Count)
            {
                return Task.FromResult(Array.Empty<string>());
            }

            var effectiveStart = (int)Math.Max(0, start);
            var effectiveStop = stop < 0 ? ordered.Count - 1 : (int)Math.Min(ordered.Count - 1, stop);
            if (effectiveStop < effectiveStart)
            {
                return Task.FromResult(Array.Empty<string>());
            }

            return Task.FromResult(ordered.GetRange(effectiveStart, effectiveStop - effectiveStart + 1).ToArray());
        }
    }
}
