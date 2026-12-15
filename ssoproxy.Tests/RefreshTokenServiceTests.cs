using gd.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using ssoproxy.Controllers;
using ssoproxy.Core;
using ssoproxy.Models;
using ssoproxy.Repository.Redis;
using ssoproxy.Services.Auth;
using Xunit;

namespace ssoproxy.Tests;

public class RefreshTokenServiceTests
{
    private static IConfiguration BuildConfiguration(
        int accessExpiryMinutes = 30,
        int refreshExpiryMinutes = 480,
        int graceWindowSeconds = 10)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwe:Secret"] = "unit-test-256-bit-random-secret-key-0123456789",
                ["Jwe:KeyId"] = "v1",
                ["Jwe:TokenExpiryMinutes"] = accessExpiryMinutes.ToString(),
                ["Jwe:RefreshTokenExpiryMinutes"] = refreshExpiryMinutes.ToString(),
                ["Jwe:RefreshGraceWindowSeconds"] = graceWindowSeconds.ToString(),
                ["Security:RequireSecureCookie"] = "false"
            })
            .Build();
    }

    /// <summary>
    /// TC-04：登入成功簽發雙憑證，Redis 寫入 refresh:{hash}、family Set 與 idno Set，且帶出固定絕對截止時間。
    /// </summary>
    [Fact]
    public async Task TC04_IssueTokenPairAndLoginService_IssuesDualTokensAndWritesRedisIndices()
    {
        var startUtc = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(startUtc);
        var redis = new InMemoryRedisDatabase(clock);
        var config = BuildConfiguration();
        var tokenService = new TokenService(redis, config, clock);
        var loginService = new LoginService(tokenService, config);

        var loginResult = await loginService.AuthenticateAsync("Y789000130", "0000");

        Assert.True(loginResult.Success);
        Assert.False(string.IsNullOrWhiteSpace(loginResult.Token));
        Assert.False(string.IsNullOrWhiteSpace(loginResult.RefreshToken));
        Assert.Equal(30, loginResult.ExpiresInMinutes);
        Assert.Equal(480, loginResult.RefreshExpiresInMinutes);
        Assert.Equal(startUtc.AddMinutes(480), loginResult.RefreshExpiresAtUtc);
        Assert.True(tokenService.CheckJWEToken(loginResult.Token!));

        // 驗證 Redis 不存放明文 Refresh Token，只存放 SHA-256 雜湊鍵值
        Assert.DoesNotContain(loginResult.RefreshToken!, redis.StringKeys);
        var refreshHash = TokenService.ComputeTokenId(loginResult.RefreshToken!);
        var refreshKey = TokenService.GetRefreshRedisKey(refreshHash);
        Assert.True(await redis.KeyExistsAsync(refreshKey));

        var idnoFamilies = await redis.SetMembersAsync(TokenService.GetRefreshIdnoFamiliesKey("Y789000130"));
        var familyId = Assert.Single(idnoFamilies);

        var familyTokens = await redis.SetMembersAsync(TokenService.GetFamilyTokensKey(familyId));
        var familyRefreshes = await redis.SetMembersAsync(TokenService.GetFamilyRefreshesKey(familyId));
        Assert.Contains(TokenService.ComputeTokenId(loginResult.Token!), familyTokens);
        Assert.Contains(refreshHash, familyRefreshes);
    }

    /// <summary>
    /// TC-05：有效 Refresh Token 執行輪換，GETDEL 消耗舊值並寫入 used，新雙憑證繼承同一 FamilyId 與 AbsoluteExpiresAtUtc。
    /// </summary>
    [Fact]
    public async Task TC05_RefreshTokenAsync_WhenValid_RotatesTokensAndInheritsAbsoluteExpiry()
    {
        var startUtc = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(startUtc);
        var redis = new InMemoryRedisDatabase(clock);
        var tokenService = new TokenService(redis, BuildConfiguration(), clock);

        var initial = await tokenService.IssueTokenPairAsync("Y789000130", "{\"id\":\"Y789000130\"}");
        clock.Advance(TimeSpan.FromMinutes(30));

        var rotated = await tokenService.RefreshTokenAsync(initial.RefreshToken);

        Assert.NotEqual(initial.AccessToken, rotated.AccessToken);
        Assert.NotEqual(initial.RefreshToken, rotated.RefreshToken);
        Assert.Equal(initial.FamilyId, rotated.FamilyId);
        Assert.Equal(initial.RefreshExpiresAtUtc, rotated.RefreshExpiresAtUtc);
        Assert.Equal(30, rotated.AccessExpiresInMinutes);

        var oldHash = TokenService.ComputeTokenId(initial.RefreshToken);
        var newHash = TokenService.ComputeTokenId(rotated.RefreshToken);
        Assert.False(await redis.KeyExistsAsync(TokenService.GetRefreshRedisKey(oldHash)));
        Assert.True(await redis.KeyExistsAsync(TokenService.GetUsedRefreshRedisKey(oldHash)));
        Assert.True(await redis.KeyExistsAsync(TokenService.GetRefreshRedisKey(newHash)));

        var validatedUser = await tokenService.ValidateTokenAsync($"Bearer {rotated.AccessToken}");
        Assert.Equal("{\"id\":\"Y789000130\"}", validatedUser);
    }

    /// <summary>
    /// TC-06：距離 AbsoluteExpiresAtUtc 僅剩 10 分鐘（小於預設 30 分鐘）時刷新，新 Access Token 效期與 Redis TTL 皆截斷至 10 分鐘。
    /// </summary>
    [Fact]
    public async Task TC06_RefreshTokenAsync_WhenRemainingLessThanAccessTtl_TruncatesAccessTokenExpiry()
    {
        var startUtc = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(startUtc);
        var redis = new InMemoryRedisDatabase(clock);
        var tokenService = new TokenService(redis, BuildConfiguration(accessExpiryMinutes: 30, refreshExpiryMinutes: 480), clock);

        var initial = await tokenService.IssueTokenPairAsync("Y789000130", "{\"id\":\"Y789000130\"}");

        // 推進 470 分鐘，距離 480 分鐘絕對上限僅剩 10 分鐘
        clock.Advance(TimeSpan.FromMinutes(470));

        var rotated = await tokenService.RefreshTokenAsync(initial.RefreshToken);

        Assert.Equal(10, rotated.AccessExpiresInMinutes);
        Assert.Equal(initial.RefreshExpiresAtUtc, rotated.AccessExpiresAtUtc);
        Assert.Equal(initial.RefreshExpiresAtUtc, rotated.RefreshExpiresAtUtc);

        var newAccessKey = TokenService.GetTokenRedisKey(rotated.AccessToken);
        var newAccessTtl = await redis.GetTimeToLiveAsync(newAccessKey);
        Assert.NotNull(newAccessTtl);
        Assert.True(newAccessTtl!.Value <= TimeSpan.FromMinutes(10));
    }

    /// <summary>
    /// TC-07：舊 Access Token 尚餘 25 分鐘時主動提前刷新，應呼叫 KeyExpireAsync 將舊 Access Token TTL 縮短至寬限期（10 秒）。
    /// </summary>
    [Fact]
    public async Task TC07_RefreshTokenAsync_WhenProactiveRefresh_ShortensOldAccessTokenTtlToGraceWindow()
    {
        var startUtc = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(startUtc);
        var redis = new InMemoryRedisDatabase(clock);
        var tokenService = new TokenService(redis, BuildConfiguration(accessExpiryMinutes: 30, refreshExpiryMinutes: 480, graceWindowSeconds: 10), clock);

        var initial = await tokenService.IssueTokenPairAsync("Y789000130", "{\"id\":\"Y789000130\"}");

        // 僅過 5 分鐘（舊 Access Token 尚餘 25 分鐘）即提前刷新
        clock.Advance(TimeSpan.FromMinutes(5));
        await tokenService.RefreshTokenAsync(initial.RefreshToken);

        var oldAccessKey = TokenService.GetTokenRedisKey(initial.AccessToken);
        Assert.Contains(redis.ExpireCalls, call => call.Key == oldAccessKey && call.Expiry == TimeSpan.FromSeconds(10));

        var remainingOldTtl = await redis.GetTimeToLiveAsync(oldAccessKey);
        Assert.NotNull(remainingOldTtl);
        Assert.True(remainingOldTtl!.Value <= TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// TC-08：舊 Refresh Token 剛被消耗且尚在 10 秒寬限期內，併發重送同一舊 Refresh Token 應解密回傳相同新雙憑證，且不觸發吊銷。
    /// </summary>
    [Fact]
    public async Task TC08_RefreshTokenAsync_WithinGraceWindow_ReturnsSameRotatedPairWithoutRevoking()
    {
        var startUtc = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(startUtc);
        var redis = new InMemoryRedisDatabase(clock);
        var tokenService = new TokenService(redis, BuildConfiguration(graceWindowSeconds: 10), clock);

        var initial = await tokenService.IssueTokenPairAsync("Y789000130", "{\"id\":\"Y789000130\"}");
        clock.Advance(TimeSpan.FromMinutes(30));

        var firstRotation = await tokenService.RefreshTokenAsync(initial.RefreshToken);

        // 5 秒後（仍在 10 秒寬限期內）併發請求重送舊 Refresh Token
        clock.Advance(TimeSpan.FromSeconds(5));
        var graceRotation = await tokenService.RefreshTokenAsync(initial.RefreshToken);

        Assert.Equal(firstRotation.AccessToken, graceRotation.AccessToken);
        Assert.Equal(firstRotation.RefreshToken, graceRotation.RefreshToken);
        Assert.Equal(firstRotation.FamilyId, graceRotation.FamilyId);
        Assert.Equal(firstRotation.RefreshExpiresAtUtc, graceRotation.RefreshExpiresAtUtc);

        // 確認未觸發吊銷：第一次輪換出的憑證依然有效
        var validated = await tokenService.ValidateTokenAsync($"Bearer {firstRotation.AccessToken}");
        Assert.Equal("{\"id\":\"Y789000130\"}", validated);
    }

    /// <summary>
    /// TC-09：超過 10 秒寬限期後重送已消耗舊 Refresh Token，應觸發 Reuse Detection 僅吊銷 FamilyId-A，同帳號 FamilyId-B 維持有效。
    /// </summary>
    [Fact]
    public async Task TC09_RefreshTokenAsync_BeyondGraceWindow_TriggersReuseDetectionAndRevokesOnlyCompromisedFamily()
    {
        var startUtc = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(startUtc);
        var redis = new InMemoryRedisDatabase(clock);
        var tokenService = new TokenService(redis, BuildConfiguration(graceWindowSeconds: 10), clock);

        // 同帳號兩台裝置登入建立兩條獨立登入鏈 FamilyA 與 FamilyB
        var familyAInitial = await tokenService.IssueTokenPairAsync("Y789000130", "{\"id\":\"Y789000130\"}");
        var familyBInitial = await tokenService.IssueTokenPairAsync("Y789000130", "{\"id\":\"Y789000130\"}");

        clock.Advance(TimeSpan.FromMinutes(10));
        var familyARotated = await tokenService.RefreshTokenAsync(familyAInitial.RefreshToken);

        // 超過 10 秒寬限期後重放 FamilyA 的舊 Refresh Token
        clock.Advance(TimeSpan.FromSeconds(11));
        var ex = await Assert.ThrowsAsync<GDException>(() => tokenService.RefreshTokenAsync(familyAInitial.RefreshToken));
        Assert.Equal(SsoProxyCode.InvalidToken.Code, ex.ErrorCode);

        // FamilyA 最新 Access Token 與 Refresh Token 皆應立即失效
        var accessEx = await Assert.ThrowsAsync<GDException>(() => tokenService.ValidateTokenAsync($"Bearer {familyARotated.AccessToken}"));
        Assert.Equal(SsoProxyCode.InvalidToken.Code, accessEx.ErrorCode);

        await Assert.ThrowsAsync<GDException>(() => tokenService.RefreshTokenAsync(familyARotated.RefreshToken));

        // 同帳號另一裝置 FamilyB 應不受影響
        var familyBUser = await tokenService.ValidateTokenAsync($"Bearer {familyBInitial.AccessToken}");
        Assert.Equal("{\"id\":\"Y789000130\"}", familyBUser);

        var familyBRotated = await tokenService.RefreshTokenAsync(familyBInitial.RefreshToken);
        Assert.Equal(familyBInitial.FamilyId, familyBRotated.FamilyId);
    }

    /// <summary>
    /// TC-10：Refresh Token 達 AbsoluteExpiresAtUtc 上限或已自然過期不存在時，應拒絕刷新並拋出 TokenExpired (SSO-003)。
    /// </summary>
    [Fact]
    public async Task TC10_RefreshTokenAsync_WhenAbsoluteExpiryReachedOrExpired_ThrowsTokenExpired()
    {
        var startUtc = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(startUtc);
        var redis = new InMemoryRedisDatabase(clock);
        var tokenService = new TokenService(redis, BuildConfiguration(accessExpiryMinutes: 30, refreshExpiryMinutes: 480), clock);

        var pair1 = await tokenService.IssueTokenPairAsync("Y789000130", "{\"id\":\"Y789000130\"}");
        var pair2 = await tokenService.IssueTokenPairAsync("Y789000130", "{\"id\":\"Y789000130\"}");

        // 情境 1：Redis TTL 尚未立即回收但系統時間已達 AbsoluteExpiresAtUtc
        var pair1Key = TokenService.GetRefreshRedisKey(TokenService.ComputeTokenId(pair1.RefreshToken));
        redis.ExtendKeyTtl(pair1Key, TimeSpan.FromMinutes(10));
        clock.Advance(TimeSpan.FromMinutes(480));

        var exAbsolute = await Assert.ThrowsAsync<GDException>(() => tokenService.RefreshTokenAsync(pair1.RefreshToken));
        Assert.Equal(SsoProxyCode.TokenExpired.Code, exAbsolute.ErrorCode);
        Assert.Empty(await redis.SetMembersAsync(TokenService.GetFamilyRefreshesKey(pair1.FamilyId)));

        // 情境 2：Redis TTL 自然到期不存在
        clock.Advance(TimeSpan.FromMinutes(1));
        var exNatural = await Assert.ThrowsAsync<GDException>(() => tokenService.RefreshTokenAsync(pair2.RefreshToken));
        Assert.Equal(SsoProxyCode.TokenExpired.Code, exNatural.ErrorCode);
    }

    /// <summary>
    /// TC-21：登出（AuthController / HomeController）、單筆撤銷與全帳號撤銷皆連動清除對應 familyId（或全 idno）Refresh Token。
    /// </summary>
    [Fact]
    public async Task TC21_LogoutAndManagerRevocations_RevokeAssociatedRefreshTokenFamilies()
    {
        var startUtc = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(startUtc);
        var redis = new InMemoryRedisDatabase(clock);
        var config = BuildConfiguration();
        var tokenService = new TokenService(redis, config, clock);

        // 1. 單筆撤銷（RevokeSingleTokenAsync）：僅撤銷 Device A，不影響同帳號 Device B
        var deviceA = await tokenService.IssueTokenPairAsync("A111111111", "{\"id\":\"A111111111\"}");
        var deviceB = await tokenService.IssueTokenPairAsync("A111111111", "{\"id\":\"A111111111\"}");

        var singleRevoke = await tokenService.RevokeSingleTokenAsync(TokenService.ComputeTokenId(deviceA.AccessToken));
        Assert.True(singleRevoke.Revoked);
        await Assert.ThrowsAsync<GDException>(() => tokenService.RefreshTokenAsync(deviceA.RefreshToken));
        var deviceBRotated = await tokenService.RefreshTokenAsync(deviceB.RefreshToken);
        Assert.Equal(deviceB.FamilyId, deviceBRotated.FamilyId);

        // 2. 全帳號撤銷（RevokeTokensByIdnoAsync）：清除該帳號所有 Refresh Token
        var deviceC = await tokenService.IssueTokenPairAsync("A111111111", "{\"id\":\"A111111111\"}");
        await tokenService.RevokeTokensByIdnoAsync("A111111111");
        await Assert.ThrowsAsync<GDException>(() => tokenService.RefreshTokenAsync(deviceBRotated.RefreshToken));
        await Assert.ThrowsAsync<GDException>(() => tokenService.RefreshTokenAsync(deviceC.RefreshToken));

        // 3. AuthController.Logout：同時撤銷 Access + Refresh 並刪除雙 Cookie
        var apiPair = await tokenService.IssueTokenPairAsync("B222222222", "{\"id\":\"B222222222\"}");
        var authHttpContext = new DefaultHttpContext();
        authHttpContext.Request.Scheme = "https";
        authHttpContext.Request.Host = new HostString("test1.gd.com");
        authHttpContext.Request.IsHttps = true;
        authHttpContext.Request.Headers.Origin = "https://test1.gd.com";
        authHttpContext.Request.Headers.Cookie = $"sso_token={apiPair.AccessToken}; sso_refresh_token={apiPair.RefreshToken}";

        var authController = new AuthController(tokenService, new LoginService(tokenService, config), config, new StubWebHostEnvironment())
        {
            ControllerContext = new ControllerContext { HttpContext = authHttpContext }
        };

        var logoutResp = await authController.Logout();
        Assert.Equal(GDExCode.Success.Code, logoutResp.Header.Code);
        await Assert.ThrowsAsync<GDException>(() => tokenService.RefreshTokenAsync(apiPair.RefreshToken));
        var authSetCookie = authHttpContext.Response.Headers.SetCookie.ToString();
        Assert.Contains("sso_token=;", authSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sso_refresh_token=;", authSetCookie, StringComparison.OrdinalIgnoreCase);

        // 4. HomeController.Logout：同時撤銷 Access + Refresh 並刪除雙 Cookie
        var webPair = await tokenService.IssueTokenPairAsync("C333333333", "{\"id\":\"C333333333\"}");
        var homeHttpContext = new DefaultHttpContext();
        homeHttpContext.Request.Scheme = "http";
        homeHttpContext.Request.Host = new HostString("test1.gd.com");
        homeHttpContext.Request.Headers.Cookie = $"sso_token={webPair.AccessToken}; sso_refresh_token={webPair.RefreshToken}";

        var homeController = new HomeController(
            new LoginService(tokenService, config),
            config,
            tokenService,
            new StubWebHostEnvironment(),
            new AlwaysValidCaptchaService())
        {
            ControllerContext = new ControllerContext { HttpContext = homeHttpContext }
        };

        await homeController.Logout("/dashboard");
        await Assert.ThrowsAsync<GDException>(() => tokenService.RefreshTokenAsync(webPair.RefreshToken));
        var homeSetCookie = homeHttpContext.Response.Headers.SetCookie.ToString();
        Assert.Contains("sso_token=;", homeSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sso_refresh_token=;", homeSetCookie, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// TC-22：IRedisDatabase 拋出連線例外時，RefreshTokenAsync 應轉換為 GDException(SsoProxyCode.RedisConnectionError / SSO-006)。
    /// </summary>
    [Fact]
    public async Task TC22_RefreshTokenAsync_WhenRedisThrows_WrapsAsRedisConnectionError()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero));
        var workingRedis = new InMemoryRedisDatabase(clock);
        var config = BuildConfiguration();
        var issuer = new TokenService(workingRedis, config, clock);
        var issued = await issuer.IssueTokenPairAsync("Y789000130", "{\"id\":\"Y789000130\"}");

        var throwingTokenService = new TokenService(new ThrowingRedisDatabase(), config, clock);

        var ex = await Assert.ThrowsAsync<GDException>(() => throwingTokenService.RefreshTokenAsync(issued.RefreshToken));
        Assert.Equal(SsoProxyCode.RedisConnectionError.Code, ex.ErrorCode);
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FakeTimeProvider(DateTimeOffset initialUtcNow)
        {
            _utcNow = initialUtcNow;
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta)
        {
            _utcNow = _utcNow.Add(delta);
        }
    }

    private sealed class InMemoryRedisDatabase : IRedisDatabase
    {
        private readonly TimeProvider _timeProvider;
        private readonly Dictionary<string, (string Value, DateTimeOffset? ExpiresAtUtc)> _strings = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _sets = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, double>> _sortedSets = new(StringComparer.Ordinal);

        public List<(string Key, TimeSpan Expiry)> ExpireCalls { get; } = [];
        public IEnumerable<string> StringKeys => _strings.Keys;

        public InMemoryRedisDatabase(TimeProvider timeProvider)
        {
            _timeProvider = timeProvider;
        }

        public void ExtendKeyTtl(string key, TimeSpan extra)
        {
            if (_strings.TryGetValue(key, out var entry) && entry.ExpiresAtUtc.HasValue)
            {
                _strings[key] = (entry.Value, entry.ExpiresAtUtc.Value.Add(extra));
            }
        }

        public Task<string?> GetStringAsync(string key)
        {
            if (_strings.TryGetValue(key, out var entry))
            {
                if (!entry.ExpiresAtUtc.HasValue || entry.ExpiresAtUtc.Value > _timeProvider.GetUtcNow())
                {
                    return Task.FromResult<string?>(entry.Value);
                }

                _strings.Remove(key);
            }

            return Task.FromResult<string?>(null);
        }

        public Task<string?> GetDeleteStringAsync(string key)
        {
            if (_strings.TryGetValue(key, out var entry))
            {
                _strings.Remove(key);
                if (!entry.ExpiresAtUtc.HasValue || entry.ExpiresAtUtc.Value > _timeProvider.GetUtcNow())
                {
                    return Task.FromResult<string?>(entry.Value);
                }
            }

            return Task.FromResult<string?>(null);
        }

        public Task SetStringAsync(string key, string value, TimeSpan? expiry = null)
        {
            DateTimeOffset? expiresAt = expiry.HasValue ? _timeProvider.GetUtcNow().Add(expiry.Value) : null;
            _strings[key] = (value, expiresAt);
            return Task.CompletedTask;
        }

        public Task<bool> RemoveAsync(string key)
        {
            var removedString = _strings.Remove(key);
            var removedSet = _sets.Remove(key);
            var removedZSet = _sortedSets.Remove(key);
            return Task.FromResult(removedString || removedSet || removedZSet);
        }

        public Task<TimeSpan?> GetTimeToLiveAsync(string key)
        {
            if (_strings.TryGetValue(key, out var entry))
            {
                if (!entry.ExpiresAtUtc.HasValue)
                {
                    return Task.FromResult<TimeSpan?>(null);
                }

                var remaining = entry.ExpiresAtUtc.Value - _timeProvider.GetUtcNow();
                if (remaining > TimeSpan.Zero)
                {
                    return Task.FromResult<TimeSpan?>(remaining);
                }

                _strings.Remove(key);
            }

            return Task.FromResult<TimeSpan?>(null);
        }

        public Task<bool> KeyExpireAsync(string key, TimeSpan expiry)
        {
            ExpireCalls.Add((key, expiry));
            if (_strings.TryGetValue(key, out var entry))
            {
                _strings[key] = (entry.Value, _timeProvider.GetUtcNow().Add(expiry));
                return Task.FromResult(true);
            }

            return Task.FromResult(_sets.ContainsKey(key) || _sortedSets.ContainsKey(key));
        }

        public Task<bool> KeyExistsAsync(string key)
        {
            if (_strings.TryGetValue(key, out var entry))
            {
                if (!entry.ExpiresAtUtc.HasValue || entry.ExpiresAtUtc.Value > _timeProvider.GetUtcNow())
                {
                    return Task.FromResult(true);
                }

                _strings.Remove(key);
                return Task.FromResult(false);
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
            => Task.FromResult(_sets.TryGetValue(key, out var set) && set.Remove(value));

        public Task<string[]> SetMembersAsync(string key)
            => Task.FromResult(_sets.TryGetValue(key, out var set) ? set.ToArray() : Array.Empty<string>());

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
            => Task.FromResult(_sortedSets.TryGetValue(key, out var zset) && zset.TryGetValue(member, out var score) ? (double?)score : null);

        public Task<bool> SortedSetRemoveAsync(string key, string member)
            => Task.FromResult(_sortedSets.TryGetValue(key, out var zset) && zset.Remove(member));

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
            if (!_sortedSets.TryGetValue(key, out var zset))
            {
                return Task.FromResult(Array.Empty<string>());
            }

            return Task.FromResult(zset
                .Where(kv => kv.Value >= minScore && kv.Value <= maxScore)
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key)
                .ToArray());
        }
    }

    private sealed class ThrowingRedisDatabase : IRedisDatabase
    {
        public Task<string?> GetStringAsync(string key) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task<string?> GetDeleteStringAsync(string key) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task SetStringAsync(string key, string value, TimeSpan? expiry = null) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task<bool> RemoveAsync(string key) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task<TimeSpan?> GetTimeToLiveAsync(string key) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task<bool> KeyExpireAsync(string key, TimeSpan expiry) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task<bool> KeyExistsAsync(string key) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task SetAddAsync(string key, string value, TimeSpan? expiry = null) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task<bool> SetRemoveAsync(string key, string value) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task<string[]> SetMembersAsync(string key) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task SortedSetAddAsync(string key, string member, double score) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task<double?> SortedSetScoreAsync(string key, string member) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task<bool> SortedSetRemoveAsync(string key, string member) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task<long> SortedSetRemoveRangeByScoreAsync(string key, double start, double stop) => throw new InvalidOperationException("Simulated Redis outage.");
        public Task<string[]> SortedSetRangeByScoreDescendingAsync(string key, double minScore = double.NegativeInfinity, double maxScore = double.PositiveInfinity)
            => throw new InvalidOperationException("Simulated Redis outage.");
    }

    private sealed class AlwaysValidCaptchaService : ICaptchaService
    {
        public Task<bool> ValidateAsync(string? captchaId, string? userInput, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    private sealed class StubWebHostEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "ssoproxy";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = "Production";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
