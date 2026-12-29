using gd.Core;
using Microsoft.Extensions.Configuration;
using ssoproxy.Core;
using ssoproxy.Repository.Redis;
using ssoproxy.Services.Auth;
using Xunit;

namespace ssoproxy.Tests;

public class TokenServiceTests
{
    private static IConfiguration BuildTestConfiguration(string? secret = null, string? keyId = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Jwe:Secret"] = secret ?? "unit-test-256-bit-random-secret-key-0123456789",
            ["Jwe:TokenExpiryMinutes"] = "30"
        };

        if (keyId is not null)
        {
            values["Jwe:KeyId"] = keyId;
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
    }

    /// <summary>
    /// 測試 `TokenService` 的建構子，當 JWE Secret 缺失時，是否能拋出 `InvalidOperationException`。
    /// </summary>
    /// <returns></returns>
    [Fact]
    public void Constructor_WhenJweSecretMissing_ThrowsInvalidOperationException()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwe:Secret"] = ""
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() => new TokenService(new InMemoryRedisDatabase(), config));
    }

    /// <summary>
    /// 測試 `TokenService` 的建構子，當 JWE Secret 長度小於 32 bytes 時，是否能拋出 `InvalidOperationException`。
    /// </summary>
    /// <returns></returns>
    [Fact]
    public void Constructor_WhenJweSecretShorterThan32Bytes_ThrowsInvalidOperationException()
    {
        var config = BuildTestConfiguration(secret: "too-short-secret");

        Assert.Throws<InvalidOperationException>(() => new TokenService(new InMemoryRedisDatabase(), config));
    }

    /// <summary>
    /// 測試 `TokenService` 的建構子，當 JWE Secret 是有效的 Base64 編碼時，是否能成功產生並驗證 Token。
    /// </summary>
    /// <returns></returns>
    [Fact]
    public void Constructor_WhenJweSecretIsValidBase64_GeneratesAndValidatesToken()
    {
        var randomBytes = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(randomBytes);
        var base64Secret = $"base64:{Convert.ToBase64String(randomBytes)}";

        var tokenService = new TokenService(new InMemoryRedisDatabase(), BuildTestConfiguration(secret: base64Secret, keyId: "k2026"));
        var token = tokenService.GenerateJweToken("Y789000130");

        Assert.True(tokenService.CheckJWEToken(token));
    }

    /// <summary>
    /// 測試 `TokenService.CheckJWEToken` 方法，當 JWE Protected Header 被竄改時，是否能正確返回 `false`。
    /// </summary>
    /// <returns></returns>
    [Fact]
    public void CheckJWEToken_WhenProtectedHeaderIsTampered_ReturnsFalseDueToGcmAad()
    {
        var tokenService = new TokenService(new InMemoryRedisDatabase(), BuildTestConfiguration());
        var token = tokenService.GenerateJweToken("admin");
        var parts = token.Split('.');

        // 偽造一個同樣符合 alg=dir, enc=A256GCM 格式但內容被竄改的 Protected Header
        var tamperedHeaderJson = "{\"alg\":\"dir\",\"enc\":\"A256GCM\",\"tampered\":true}";
        var tamperedHeader = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(tamperedHeaderJson))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        var tamperedToken = string.Join('.', tamperedHeader, parts[1], parts[2], parts[3], parts[4]);

        Assert.False(tokenService.CheckJWEToken(tamperedToken));
    }

    /// <summary>
    /// 測試 `TokenService.CheckJWEToken` 方法，當 Key ID 不匹配時，是否能正確返回 `false`。
    /// </summary>
    [Fact]
    public void CheckJWEToken_WhenKeyIdMismatch_ReturnsFalse()
    {
        var sharedSecret = "unit-test-256-bit-random-secret-key-0123456789";
        var issuer = new TokenService(new InMemoryRedisDatabase(), BuildTestConfiguration(secret: sharedSecret, keyId: "v1"));
        var verifier = new TokenService(new InMemoryRedisDatabase(), BuildTestConfiguration(secret: sharedSecret, keyId: "v2"));

        var token = issuer.GenerateJweToken("admin");

        Assert.False(verifier.CheckJWEToken(token));
    }

    /// <summary>
    /// 測試 `TokenService.GenerateJweToken` 方法，是否能正確生成 JWE Token。
    /// </summary>
    [Fact]
    public void GenerateJweToken_ShouldBeAcceptedByCheckJWEToken()
    {
        var tokenService = new TokenService(new InMemoryRedisDatabase(), BuildTestConfiguration());
        var token = tokenService.GenerateJweToken("admin");

        Assert.False(string.IsNullOrWhiteSpace(token));
        Assert.True(tokenService.CheckJWEToken(token));
    }

    /// <summary>
    /// TC-23：TryGetTokenExpiryUtc 應正確解析含或不含 Bearer 前綴之 JWE 過期時間，並拒絕空白或無效字串。
    /// </summary>
    [Fact]
    public void TryGetTokenExpiryUtc_WithValidJweAndBearerPrefix_ReturnsTrueAndMatchesTokenExpiry()
    {
        var tokenService = new TokenService(new InMemoryRedisDatabase(), BuildTestConfiguration());
        var beforeIssue = DateTimeOffset.UtcNow;
        var token = tokenService.GenerateJweToken("Y789000130");
        var afterIssue = DateTimeOffset.UtcNow;

        Assert.True(tokenService.TryGetTokenExpiryUtc(token, out var directExpiry));
        Assert.InRange(directExpiry, beforeIssue.AddMinutes(29), afterIssue.AddMinutes(31));

        Assert.True(tokenService.TryGetTokenExpiryUtc($"Bearer {token}", out var bearerExpiry));
        Assert.Equal(directExpiry, bearerExpiry);

        Assert.False(tokenService.TryGetTokenExpiryUtc(string.Empty, out _));
        Assert.False(tokenService.TryGetTokenExpiryUtc("invalid.token.value", out _));
    }

    /// <summary>
    /// 測試 `TokenService.GetOnlineIdnosAsync` 方法，當預設頁面大小為 100 時，是否能正確分頁並返回所有有效 IDNO。
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task GetOnlineIdnosAsync_DefaultPageSize100_PaginatesAllActiveIdnos()
    {
        var redis = new InMemoryRedisDatabase();
        var tokenService = new TokenService(redis, BuildTestConfiguration());

        for (var i = 1; i <= 105; i++)
        {
            var idno = $"A{i:D9}";
            var token = tokenService.GenerateJweToken(idno);
            await tokenService.AddTokenAsync(token, $"{{\"id\":\"{idno}\"}}", TimeSpan.FromMinutes(30));
        }

        var page1 = await tokenService.GetOnlineIdnosAsync();
        var page2 = await tokenService.GetOnlineIdnosAsync(page: 2);

        Assert.Equal(105, page1.TotalCount);
        Assert.Equal(2, page1.TotalPages);
        Assert.Equal(1, page1.Page);
        Assert.Equal(100, page1.PageSize);
        Assert.Equal(100, page1.Items.Count);

        Assert.Equal(105, page2.TotalCount);
        Assert.Equal(2, page2.Page);
        Assert.Equal(5, page2.Items.Count);
    }

    /// <summary>
    /// 測試 `GetOnlineIdnosAsync` 方法，當提供 `idnoKeyword` 時，是否能正確過濾出符合條件的用戶。
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task GetOnlineIdnosAsync_WithIdnoKeyword_FiltersCaseInsensitively()
    {
        var redis = new InMemoryRedisDatabase();
        var tokenService = new TokenService(redis, BuildTestConfiguration());

        var token1 = tokenService.GenerateJweToken("Y789000130");
        var token2 = tokenService.GenerateJweToken("A123456789");
        await tokenService.AddTokenAsync(token1, "{\"id\":\"Y789000130\"}", TimeSpan.FromMinutes(30));
        await tokenService.AddTokenAsync(token2, "{\"id\":\"A123456789\"}", TimeSpan.FromMinutes(30));

        var filtered = await tokenService.GetOnlineIdnosAsync(idnoKeyword: "y7890");

        Assert.Equal(1, filtered.TotalCount);
        Assert.Single(filtered.Items);
        Assert.Equal("Y789000130", filtered.Items[0].Idno);
        Assert.Equal(1, filtered.Items[0].ActiveTokenCount);
    }

    /// <summary>
    /// 測試 `RevokeTokensByIdnoAsync` 方法，當提供 `idno` 時，是否能正確移除該用戶的所有 Token。
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task RevokeTokensByIdnoAsync_RemovesAllTokensAndInvalidatesValidation()
    {
        var redis = new InMemoryRedisDatabase();
        var tokenService = new TokenService(redis, BuildTestConfiguration());

        var token1 = tokenService.GenerateJweToken("Y789000130");
        var token2 = tokenService.GenerateJweToken("Y789000130");
        var otherToken = tokenService.GenerateJweToken("B222222222");

        await tokenService.AddTokenAsync(token1, "{\"id\":\"Y789000130\"}", TimeSpan.FromMinutes(30));
        await tokenService.AddTokenAsync(token2, "{\"id\":\"Y789000130\"}", TimeSpan.FromMinutes(30));
        await tokenService.AddTokenAsync(otherToken, "{\"id\":\"B222222222\"}", TimeSpan.FromMinutes(30));

        var revokeResult = await tokenService.RevokeTokensByIdnoAsync("Y789000130");

        Assert.Equal("Y789000130", revokeResult.Idno);
        Assert.Equal(2, revokeResult.RevokedCount);

        var ex1 = await Assert.ThrowsAsync<GDException>(() => tokenService.ValidateTokenAsync($"Bearer {token1}"));
        Assert.Equal(SsoProxyCode.InvalidToken.Code, ex1.ErrorCode);

        var ex2 = await Assert.ThrowsAsync<GDException>(() => tokenService.ValidateTokenAsync($"Bearer {token2}"));
        Assert.Equal(SsoProxyCode.InvalidToken.Code, ex2.ErrorCode);

        var otherUserJson = await tokenService.ValidateTokenAsync($"Bearer {otherToken}");
        Assert.Equal("{\"id\":\"B222222222\"}", otherUserJson);

        var online = await tokenService.GetOnlineIdnosAsync();
        Assert.Equal(1, online.TotalCount);
        Assert.Equal("B222222222", online.Items[0].Idno);
    }

    /// <summary>
    /// 測試 `RemoveTokenAsync` 方法，當提供 `token` 時，是否能正確移除該 Token。
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task RemoveTokenAsync_UpdatesIndexAndRemovesIdnoOnlyWhenLastTokenRemoved()
    {
        var redis = new InMemoryRedisDatabase();
        var tokenService = new TokenService(redis, BuildTestConfiguration());

        var token1 = tokenService.GenerateJweToken("C333333333");
        var token2 = tokenService.GenerateJweToken("C333333333");
        await tokenService.AddTokenAsync(token1, "{\"id\":\"C333333333\"}", TimeSpan.FromMinutes(30));
        await tokenService.AddTokenAsync(token2, "{\"id\":\"C333333333\"}", TimeSpan.FromMinutes(30));

        var removedFirst = await tokenService.RemoveTokenAsync(token1);
        Assert.True(removedFirst);

        var afterFirst = await tokenService.GetOnlineIdnosAsync("C333333333");
        Assert.Equal(1, afterFirst.TotalCount);
        Assert.Equal(1, afterFirst.Items[0].ActiveTokenCount);

        var removedSecond = await tokenService.RemoveTokenAsync(token2);
        Assert.True(removedSecond);

        var afterSecond = await tokenService.GetOnlineIdnosAsync("C333333333");
        Assert.Equal(0, afterSecond.TotalCount);
        Assert.Empty(afterSecond.Items);
    }

    /// <summary>
    /// 測試 `GetOnlineIdnosAsync` 方法，當 Redis 中的 Token 綁定的過期時間到達時，是否能自動移除該 Token。
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task GetOnlineIdnosAsync_PrunesExpiredEntriesAutomatically()
    {
        var redis = new InMemoryRedisDatabase();
        var tokenService = new TokenService(redis, BuildTestConfiguration());

        var activeToken = tokenService.GenerateJweToken("D444444444");
        var staleToken = tokenService.GenerateJweToken("E555555555");
        await tokenService.AddTokenAsync(activeToken, "{\"id\":\"D444444444\"}", TimeSpan.FromMinutes(30));
        await tokenService.AddTokenAsync(staleToken, "{\"id\":\"E555555555\"}", TimeSpan.FromMinutes(30));

        // 模擬 Redis 自然到期移除該 token 字串鍵
        redis.ExpireStringImmediately(TokenService.GetTokenRedisKey(staleToken));

        var online = await tokenService.GetOnlineIdnosAsync();

        Assert.Equal(1, online.TotalCount);
        Assert.Single(online.Items);
        Assert.Equal("D444444444", online.Items[0].Idno);
    }

    /// <summary>
    /// 測試 `AddTokenAsync` 方法，當 Redis 中已經存在相同 IDNO 的 Token 時，是否能正確更新該 Token。
    /// </summary>
    /// <returns></returns>
    [Fact]
    public async Task AddTokenAsync_UpdatesExistingToken()
    {
        var redis = new InMemoryRedisDatabase();
        var tokenService = new TokenService(redis, BuildTestConfiguration());
        var token = tokenService.GenerateJweToken("E555555555");

        await tokenService.AddTokenAsync(token, "{\"id\":\"E555555555\",\"ver\":1}", TimeSpan.FromMinutes(10));
        await tokenService.AddTokenAsync(token, "{\"id\":\"E555555555\",\"ver\":2}", TimeSpan.FromMinutes(30));

        var validated = await tokenService.ValidateTokenAsync($"Bearer {token}");
        var online = await tokenService.GetOnlineIdnosAsync("E555555555");

        Assert.Equal("{\"id\":\"E555555555\",\"ver\":2}", validated);
        Assert.Single(online.Items);
        Assert.Equal(1, online.Items[0].ActiveTokenCount);
    }

    /// <summary>
    /// TC-01：傳入合法金鑰簽發但 exp 已過期的 JWE Bearer Token，應拋出 SsoProxyCode.TokenExpired (SSO-003)。
    /// </summary>
    [Fact]
    public async Task TC01_ValidateTokenAsync_WhenJweIsExpired_ThrowsTokenExpired()
    {
        var clock = new AdjustableTimeProvider(new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero));
        var redis = new InMemoryRedisDatabase(clock);
        var tokenService = new TokenService(redis, BuildTestConfiguration(), clock);

        var token = tokenService.GenerateJweToken("Y789000130");
        await tokenService.AddTokenAsync(token, "{\"id\":\"Y789000130\"}", TimeSpan.FromMinutes(30));

        // 推進時間超過 30 分鐘（Access Token 過期）
        clock.Advance(TimeSpan.FromMinutes(31));

        var ex = await Assert.ThrowsAsync<GDException>(() => tokenService.ValidateTokenAsync($"Bearer {token}"));
        Assert.Equal(SsoProxyCode.TokenExpired.Code, ex.ErrorCode);
    }

    /// <summary>
    /// TC-02：傳入遭竄改或格式錯誤之 JWE 字串，應拋出 SsoProxyCode.InvalidToken (SSO-001)。
    /// </summary>
    [Fact]
    public async Task TC02_ValidateTokenAsync_WhenJweIsTamperedOrMalformed_ThrowsInvalidToken()
    {
        var redis = new InMemoryRedisDatabase();
        var tokenService = new TokenService(redis, BuildTestConfiguration());

        var token = tokenService.GenerateJweToken("Y789000130");
        var parts = token.Split('.');
        var tamperedToken = string.Join('.', parts[0], parts[1], parts[2], parts[3] + "x", parts[4]);

        var exTampered = await Assert.ThrowsAsync<GDException>(() => tokenService.ValidateTokenAsync($"Bearer {tamperedToken}"));
        Assert.Equal(SsoProxyCode.InvalidToken.Code, exTampered.ErrorCode);

        var exMalformed = await Assert.ThrowsAsync<GDException>(() => tokenService.ValidateTokenAsync("Bearer not-a-valid-jwe"));
        Assert.Equal(SsoProxyCode.InvalidToken.Code, exMalformed.ErrorCode);
    }

    /// <summary>
    /// TC-03：傳入尚未過期之合法 JWE，但 Redis 查無鍵值（已登出或被撤銷），應維持拋出 InvalidToken (SSO-001) 而非 SSO-003。
    /// </summary>
    [Fact]
    public async Task TC03_ValidateTokenAsync_WhenUnexpiredJweMissingInRedis_ThrowsInvalidTokenNotExpired()
    {
        var clock = new AdjustableTimeProvider(new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero));
        var redis = new InMemoryRedisDatabase(clock);
        var tokenService = new TokenService(redis, BuildTestConfiguration(), clock);

        var token = tokenService.GenerateJweToken("Y789000130");
        await tokenService.AddTokenAsync(token, "{\"id\":\"Y789000130\"}", TimeSpan.FromMinutes(30));

        // 模擬已登出或後台撤銷：尚未過期但 Redis 鍵值已移除
        await tokenService.RemoveTokenAsync(token);

        var ex = await Assert.ThrowsAsync<GDException>(() => tokenService.ValidateTokenAsync($"Bearer {token}"));
        Assert.Equal(SsoProxyCode.InvalidToken.Code, ex.ErrorCode);
    }

    private sealed class AdjustableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public AdjustableTimeProvider(DateTimeOffset initialUtcNow)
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

        public InMemoryRedisDatabase(TimeProvider? timeProvider = null)
        {
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public void ExpireStringImmediately(string key)
        {
            _strings.Remove(key);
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
        {
            if (_sets.TryGetValue(key, out var set))
            {
                return Task.FromResult(set.Remove(value));
            }

            return Task.FromResult(false);
        }

        public Task<string[]> SetMembersAsync(string key)
        {
            if (_sets.TryGetValue(key, out var set))
            {
                return Task.FromResult(set.ToArray());
            }

            return Task.FromResult(Array.Empty<string>());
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
            if (_sortedSets.TryGetValue(key, out var zset))
            {
                return Task.FromResult(zset.Remove(member));
            }

            return Task.FromResult(false);
        }

        public Task<long> SortedSetRemoveRangeByScoreAsync(string key, double start, double stop)
        {
            if (!_sortedSets.TryGetValue(key, out var zset))
            {
                return Task.FromResult(0L);
            }

            var toRemove = zset
                .Where(kv => kv.Value >= start && kv.Value <= stop)
                .Select(kv => kv.Key)
                .ToList();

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

            var ordered = zset
                .Where(kv => kv.Value >= minScore && kv.Value <= maxScore)
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key)
                .ToArray();

            return Task.FromResult(ordered);
        }
    }
}
