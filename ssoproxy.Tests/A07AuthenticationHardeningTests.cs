using System.Text.Json;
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

public class A07AuthenticationHardeningTests
{
    private static string RepoRoot => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", ".."));

    private static IConfiguration BuildTokenConfig()
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwe:Secret"] = "unit-test-256-bit-random-secret-key-0123456789",
                ["Jwe:TokenExpiryMinutes"] = "30"
            })
            .Build();
    }

    [Fact]
    public async Task TokenService_DoesNotExposeRawTokenInRedisKeysOrManagementApi()
    {
        var redis = new TrackingRedisDatabase();
        var tokenService = new TokenService(redis, BuildTokenConfig());

        var rawToken = tokenService.GenerateJweToken("A123456789");
        await tokenService.AddTokenAsync(rawToken, "{\"id\":\"A123456789\"}", TimeSpan.FromMinutes(30));

        Assert.DoesNotContain(rawToken, redis.Keys);
        var setMembers = await redis.SetMembersAsync($"{TokenService.IdnoTokensRedisKeyPrefix}A123456789");
        Assert.DoesNotContain(rawToken, setMembers);

        var expectedTokenId = TokenService.ComputeTokenId(rawToken);
        Assert.Contains(expectedTokenId, setMembers);

        var page = await tokenService.GetOnlineIdnosAsync("A123456789");
        Assert.Single(page.Items);
        var detail = Assert.Single(page.Items[0].Tokens);
        Assert.Equal(expectedTokenId, detail.TokenId);
        Assert.Equal(64, detail.TokenId.Length);
        Assert.False(string.IsNullOrWhiteSpace(detail.MaskedToken));

        Assert.Null(typeof(ActiveTokenDetail).GetProperty("Token"));

        var serialized = JsonSerializer.Serialize(page);
        Assert.DoesNotContain(rawToken, serialized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TokenService_RevokeSingleTokenByTokenIdAndRawToken_InvalidatesSession()
    {
        var redis = new TrackingRedisDatabase();
        var tokenService = new TokenService(redis, BuildTokenConfig());

        var token1 = tokenService.GenerateJweToken("B222222222");
        var token2 = tokenService.GenerateJweToken("B222222222");
        await tokenService.AddTokenAsync(token1, "{\"id\":\"B222222222\"}", TimeSpan.FromMinutes(30));
        await tokenService.AddTokenAsync(token2, "{\"id\":\"B222222222\"}", TimeSpan.FromMinutes(30));

        var token1Id = TokenService.ComputeTokenId(token1);
        var revokeById = await tokenService.RevokeSingleTokenAsync(token1Id);
        Assert.True(revokeById.Revoked);

        var ex1 = await Assert.ThrowsAsync<GDException>(() => tokenService.ValidateTokenAsync($"Bearer {token1}"));
        Assert.Equal(SsoProxyCode.InvalidToken.Code, ex1.ErrorCode);

        var stillValid = await tokenService.ValidateTokenAsync($"Bearer {token2}");
        Assert.Equal("{\"id\":\"B222222222\"}", stillValid);

        var revokeByRaw = await tokenService.RevokeSingleTokenAsync(token2);
        Assert.True(revokeByRaw.Revoked);

        var online = await tokenService.GetOnlineIdnosAsync("B222222222");
        Assert.Equal(0, online.TotalCount);
    }

    [Fact]
    public async Task AuthController_Logout_DeletesSsoCookieForBothCookieAndBearerAuth()
    {
        var redis = new TrackingRedisDatabase();
        var tokenService = new TokenService(redis, BuildTokenConfig());
        var token = tokenService.GenerateJweToken("C333333333");
        await tokenService.AddTokenAsync(token, "{\"id\":\"C333333333\"}", TimeSpan.FromMinutes(30));

        var cookieContext = new DefaultHttpContext();
        cookieContext.Request.Scheme = "https";
        cookieContext.Request.Host = new HostString("test1.gd.com");
        cookieContext.Request.IsHttps = true;
        cookieContext.Request.Headers.Cookie = $"sso_token={token}";
        cookieContext.Request.Headers.Origin = "https://test1.gd.com";

        var cookieController = new AuthController(tokenService, new StubLoginService(), new ConfigurationBuilder().Build(), new StubWebHostEnvironment())
        {
            ControllerContext = new ControllerContext { HttpContext = cookieContext }
        };

        var cookieResult = await cookieController.Logout();
        Assert.Equal(GDExCode.Success.Code, cookieResult.Header.Code);
        var setCookieHeader = cookieContext.Response.Headers.SetCookie.ToString();
        Assert.Contains("sso_token=;", setCookieHeader, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("expires=Thu, 01 Jan 1970", setCookieHeader, StringComparison.OrdinalIgnoreCase);

        var token2 = tokenService.GenerateJweToken("C333333333");
        await tokenService.AddTokenAsync(token2, "{\"id\":\"C333333333\"}", TimeSpan.FromMinutes(30));
        var bearerContext = new DefaultHttpContext();
        bearerContext.Request.Scheme = "https";
        bearerContext.Request.Host = new HostString("test1.gd.com");
        bearerContext.Request.IsHttps = true;
        bearerContext.Request.Headers.Authorization = $"Bearer {token2}";

        var bearerController = new AuthController(tokenService, new StubLoginService(), new ConfigurationBuilder().Build(), new StubWebHostEnvironment())
        {
            ControllerContext = new ControllerContext { HttpContext = bearerContext }
        };

        var bearerResult = await bearerController.Logout();
        Assert.Equal(GDExCode.Success.Code, bearerResult.Header.Code);
        Assert.Contains("sso_token=;", bearerContext.Response.Headers.SetCookie.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SsoCookieHelper_ScopesCookieProperlyAndSupportsHostPrefix()
    {
        var defaultConfig = new ConfigurationBuilder().Build();
        var context1 = new DefaultHttpContext();
        context1.Request.Scheme = "https";
        context1.Request.Host = new HostString("test1.gd.com");
        context1.Request.IsHttps = true;

        SsoCookieHelper.AppendAuthCookie(context1.Response, context1.Request, defaultConfig, new StubWebHostEnvironment(), "tok1", 30);
        var header1 = context1.Response.Headers.SetCookie.ToString();
        Assert.StartsWith("sso_token=tok1;", header1, StringComparison.Ordinal);
        Assert.DoesNotContain("domain=", header1, StringComparison.OrdinalIgnoreCase);

        var tldConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SsoCookieDomain"] = ".com" })
            .Build();
        var context2 = new DefaultHttpContext();
        context2.Request.Scheme = "https";
        context2.Request.Host = new HostString("test1.gd.com");
        context2.Request.IsHttps = true;
        Assert.Null(SsoCookieHelper.GetCookieDomain(tldConfig, context2.Request));

        var sharedConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["SsoCookieDomain"] = ".gd.com" })
            .Build();
        Assert.Equal(".gd.com", SsoCookieHelper.GetCookieDomain(sharedConfig, context2.Request));

        var hostPrefixConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Security:UseHostPrefixCookie"] = "true" })
            .Build();
        var context3 = new DefaultHttpContext();
        context3.Request.Scheme = "https";
        context3.Request.Host = new HostString("test1.gd.com");
        context3.Request.IsHttps = true;
        SsoCookieHelper.AppendAuthCookie(context3.Response, context3.Request, hostPrefixConfig, new StubWebHostEnvironment(), "tok3", 30);
        var header3 = context3.Response.Headers.SetCookie.ToString();
        Assert.StartsWith("__Host-sso_token=tok3;", header3, StringComparison.Ordinal);
        Assert.Contains("secure", header3, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", header3, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", header3, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConfigurationAndManagerView_AvoidHardcodedWideCookieDomainAndRawTokenUsage()
    {
        var composeRaw = File.ReadAllText(Path.Combine(RepoRoot, "docker-compose.yml"));
        Assert.DoesNotContain("SsoCookieDomain: .gd.com", composeRaw, StringComparison.Ordinal);
        Assert.Contains("SsoCookieDomain: ${SSO_COOKIE_DOMAIN:-}", composeRaw, StringComparison.Ordinal);

        var viewRaw = File.ReadAllText(Path.Combine(RepoRoot, "ssoproxymgr", "Views", "Token", "Index.cshtml"));
        Assert.Contains("tokenItem.tokenId", viewRaw, StringComparison.Ordinal);
        Assert.DoesNotContain("tokenItem.token)", viewRaw, StringComparison.Ordinal);
    }

    private sealed class TrackingRedisDatabase : IRedisDatabase
    {
        private readonly Dictionary<string, (string Value, DateTimeOffset? ExpiresAtUtc)> _strings = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _sets = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, double>> _sortedSets = new(StringComparer.Ordinal);

        public IEnumerable<string> Keys => _strings.Keys;

        public Task<string?> GetStringAsync(string key)
        {
            if (_strings.TryGetValue(key, out var entry))
            {
                if (!entry.ExpiresAtUtc.HasValue || entry.ExpiresAtUtc.Value > DateTimeOffset.UtcNow)
                {
                    return Task.FromResult<string?>(entry.Value);
                }

                _strings.Remove(key);
            }

            return Task.FromResult<string?>(null);
        }

        public Task<string?> GetDeleteStringAsync(string key)
        {
            if (_strings.Remove(key, out var entry) &&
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
            var removedString = _strings.Remove(key);
            var removedSet = _sets.Remove(key);
            var removedZSet = _sortedSets.Remove(key);
            return Task.FromResult(removedString || removedSet || removedZSet);
        }

        public Task<TimeSpan?> GetTimeToLiveAsync(string key)
        {
            if (_strings.TryGetValue(key, out var entry) && entry.ExpiresAtUtc.HasValue)
            {
                var remaining = entry.ExpiresAtUtc.Value - DateTimeOffset.UtcNow;
                return Task.FromResult<TimeSpan?>(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
            }

            return Task.FromResult<TimeSpan?>(null);
        }

        public Task<bool> KeyExpireAsync(string key, TimeSpan expiry)
        {
            if (_strings.TryGetValue(key, out var entry))
            {
                _strings[key] = (entry.Value, DateTimeOffset.UtcNow.Add(expiry));
                return Task.FromResult(true);
            }

            return Task.FromResult(_sets.ContainsKey(key) || _sortedSets.ContainsKey(key));
        }

        public Task<bool> KeyExistsAsync(string key) => Task.FromResult(_strings.ContainsKey(key));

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

        public Task<string[]> SortedSetRangeByScoreDescendingAsync(string key, double minScore = double.NegativeInfinity, double maxScore = double.PositiveInfinity)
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

    private sealed class StubLoginService : ILoginService
    {
        public Task<LoginResult> AuthenticateAsync(string idno, string password)
            => Task.FromResult(new LoginResult { Success = true, Token = "tok", Idno = idno, ExpiresInMinutes = 30 });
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
