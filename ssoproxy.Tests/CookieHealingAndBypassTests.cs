using System.Net;
using gd.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ssoproxy.Core;
using ssoproxy.Middleware;
using ssoproxy.Models;
using ssoproxy.Repository.Redis;
using ssoproxy.Services.Auth;
using Xunit;

namespace ssoproxy.Tests;

public class CookieHealingAndBypassTests
{
    [Fact]
    public void AppendAuthCookie_WhenSharedCookieDomainConfigured_DeletesHostOnlyAndSetsSharedCookie()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SsoCookieDomain"] = ".gd.com",
                ["Security:RequireSecureCookie"] = "false"
            })
            .Build();

        var context = new DefaultHttpContext();
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("test1.gd.com");

        SsoCookieHelper.AppendAuthCookie(context.Response, context.Request, config, environment: null, "valid-token", 30);

        var setCookies = context.Response.Headers.SetCookie.ToArray();
        Assert.Equal(2, setCookies.Length);

        // 第一筆：刪除 Host-Only 舊 sso_token（無 domain 屬性且過期）
        Assert.Contains("sso_token=;", setCookies[0], StringComparison.Ordinal);
        Assert.Contains("expires=Thu, 01 Jan 1970 00:00:00 GMT", setCookies[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", setCookies[0], StringComparison.OrdinalIgnoreCase);

        // 第二筆：寫入跨子網域 .gd.com sso_token
        Assert.Contains("sso_token=valid-token;", setCookies[1], StringComparison.Ordinal);
        Assert.Contains("domain=.gd.com", setCookies[1], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", setCookies[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GlobalDefenseMiddleware_WhenDuplicateSsoTokenCookiesExist_HealsHostOnlyAndNormalizesHeader()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SsoCookieDomain"] = ".gd.com",
                ["Security:RequireSecureCookie"] = "false"
            })
            .Build();

        var services = new ServiceCollection()
            .AddSingleton<IPathValidatorService>(new NeverBypassPathValidator())
            .BuildServiceProvider();

        string? downstreamCookie = null;
        string? downstreamUserInfo = null;
        var nextCalled = false;

        var middleware = new GlobalDefenseMiddleware(
            ctx =>
            {
                nextCalled = true;
                downstreamCookie = ctx.Request.Headers.Cookie.ToString();
                downstreamUserInfo = ctx.Request.Headers["X-User-Info"].ToString();
                return Task.CompletedTask;
            },
            new DummyRedisDatabase(),
            new SelectiveTokenService(validToken: "valid-shared"),
            config);

        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("test3.gd.com");
        context.Request.Path = "/etreasury";
        context.Request.Headers.Cookie = "sso_token=expired-host-only; sso_antiforgery=af123; sso_token=valid-shared";

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.True(string.IsNullOrEmpty(context.Response.Headers.Location.ToString()));
        Assert.Equal("[{\"ID\":\"Y789000130\"}]", downstreamUserInfo);
        Assert.Equal("sso_antiforgery=af123; sso_token=valid-shared", downstreamCookie);

        var setCookie = context.Response.Headers.SetCookie.ToString();
        Assert.Contains("sso_token=;", setCookie, StringComparison.Ordinal);
        Assert.Contains("expires=Thu, 01 Jan 1970 00:00:00 GMT", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GlobalDefenseMiddleware_WhenDuplicateCookiesHaveValidFirstAndExpiredLast_StillAuthenticatesAndHeals()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SsoCookieDomain"] = ".gd.com",
                ["Security:RequireSecureCookie"] = "false"
            })
            .Build();

        var services = new ServiceCollection()
            .AddSingleton<IPathValidatorService>(new NeverBypassPathValidator())
            .BuildServiceProvider();

        string? downstreamCookie = null;
        var nextCalled = false;

        var middleware = new GlobalDefenseMiddleware(
            ctx =>
            {
                nextCalled = true;
                downstreamCookie = ctx.Request.Headers.Cookie.ToString();
                return Task.CompletedTask;
            },
            new DummyRedisDatabase(),
            new SelectiveTokenService(validToken: "valid-shared"),
            config);

        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("test3.gd.com");
        context.Request.Path = "/etreasury";
        context.Request.Headers.Cookie = "sso_token=valid-shared; sso_token=expired-last";

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal("sso_token=valid-shared", downstreamCookie);
        var setCookie = context.Response.Headers.SetCookie.ToString();
        Assert.Contains("sso_token=;", setCookie, StringComparison.Ordinal);
        Assert.DoesNotContain("domain=", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GlobalDefenseMiddleware_BypassIp_UsesExactMatchNotSubstring()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BypassIP"] = "127.0.0.1,172.31.254.81"
            })
            .Build();

        var services = new ServiceCollection()
            .AddSingleton<IPathValidatorService>(new NeverBypassPathValidator())
            .BuildServiceProvider();

        // 172.31.254.8 是 172.31.254.81 的子字串，不應被放行
        var substringNextCalled = false;
        var middleware1 = new GlobalDefenseMiddleware(
            _ => { substringNextCalled = true; return Task.CompletedTask; },
            new DummyRedisDatabase(),
            new SelectiveTokenService(validToken: "none"),
            config);

        var substringContext = new DefaultHttpContext { RequestServices = services };
        substringContext.Connection.RemoteIpAddress = IPAddress.Parse("172.31.254.8");
        substringContext.Request.Path = "/api/Mgr/publish";
        substringContext.Response.Body = new MemoryStream();
        await middleware1.InvokeAsync(substringContext);

        Assert.False(substringNextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, substringContext.Response.StatusCode);

        // 172.31.254.81 精確命中，應該放行
        var exactNextCalled = false;
        var middleware2 = new GlobalDefenseMiddleware(
            _ => { exactNextCalled = true; return Task.CompletedTask; },
            new DummyRedisDatabase(),
            new SelectiveTokenService(validToken: "none"),
            config);

        var exactContext = new DefaultHttpContext { RequestServices = services };
        exactContext.Connection.RemoteIpAddress = IPAddress.Parse("172.31.254.81");
        exactContext.Request.Path = "/api/Mgr/publish";
        await middleware2.InvokeAsync(exactContext);

        Assert.True(exactNextCalled);
    }

    private sealed class NeverBypassPathValidator : IPathValidatorService
    {
        public bool IsBypassable(string requestPath) => false;
    }

    private sealed class SelectiveTokenService : ITokenService
    {
        private readonly string _validToken;

        public SelectiveTokenService(string validToken)
        {
            _validToken = validToken;
        }

        public Task<string?> ValidateTokenAsync(string? authHeader)
        {
            var token = authHeader?.Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase).Trim();
            if (string.Equals(token, _validToken, StringComparison.Ordinal))
            {
                return Task.FromResult<string?>("[{\"ID\":\"Y789000130\"}]");
            }

            throw new GDException(SsoProxyCode.InvalidToken);
        }

        public bool CheckJWEToken(string token) => false;
        public Task AddTokenAsync(string token, string userJson, TimeSpan? expiry = null) => Task.CompletedTask;
        public Task<bool> RemoveTokenAsync(string token) => Task.FromResult(false);
        public string GenerateJweToken(params string[] idno) => string.Empty;
        public Task<OnlineTokenPageResult> GetOnlineIdnosAsync(string? idnoKeyword = null, int page = 1, int pageSize = 100) => Task.FromResult(new OnlineTokenPageResult());
        public Task<RevokeIdnoTokensResult> RevokeTokensByIdnoAsync(string idno) => Task.FromResult(new RevokeIdnoTokensResult());
        public Task<RevokeSingleTokenResult> RevokeSingleTokenAsync(string token) => Task.FromResult(new RevokeSingleTokenResult());
        public Task<TokenPairResult> IssueTokenPairAsync(string idno, string userJson) => Task.FromResult(new TokenPairResult());
        public Task<TokenPairResult> RefreshTokenAsync(string refreshToken) => Task.FromResult(new TokenPairResult());
        public Task<bool> RevokeSessionByAccessTokenAsync(string accessToken) => Task.FromResult(false);
        public Task<bool> RevokeSessionByRefreshTokenAsync(string refreshToken) => Task.FromResult(false);
    }

    private sealed class DummyRedisDatabase : IRedisDatabase
    {
        public Task<string?> GetStringAsync(string key) => Task.FromResult<string?>(null);
        public Task<string?> GetDeleteStringAsync(string key) => Task.FromResult<string?>(null);
        public Task SetStringAsync(string key, string value, TimeSpan? expiry = null) => Task.CompletedTask;
        public Task<bool> RemoveAsync(string key) => Task.FromResult(false);
        public Task<TimeSpan?> GetTimeToLiveAsync(string key) => Task.FromResult<TimeSpan?>(null);
        public Task<bool> KeyExpireAsync(string key, TimeSpan expiry) => Task.FromResult(false);
        public Task<bool> KeyExistsAsync(string key) => Task.FromResult(false);
        public Task SetAddAsync(string key, string value, TimeSpan? expiry = null) => Task.CompletedTask;
        public Task<bool> SetRemoveAsync(string key, string value) => Task.FromResult(false);
        public Task<string[]> SetMembersAsync(string key) => Task.FromResult(Array.Empty<string>());
        public Task SortedSetAddAsync(string key, string member, double score) => Task.CompletedTask;
        public Task<double?> SortedSetScoreAsync(string key, string member) => Task.FromResult<double?>(null);
        public Task<bool> SortedSetRemoveAsync(string key, string member) => Task.FromResult(false);
        public Task<long> SortedSetRemoveRangeByScoreAsync(string key, double start, double stop) => Task.FromResult(0L);
        public Task<string[]> SortedSetRangeByScoreDescendingAsync(string key, double minScore = double.NegativeInfinity, double maxScore = double.PositiveInfinity) => Task.FromResult(Array.Empty<string>());
    }
}
