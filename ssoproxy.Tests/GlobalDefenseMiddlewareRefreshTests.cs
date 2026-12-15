using System.Text.Json;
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

public class GlobalDefenseMiddlewareRefreshTests
{
    private static IConfiguration BuildConfig()
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:RequireSecureCookie"] = "false"
            })
            .Build();
    }

    private static ServiceProvider BuildServices()
    {
        return new ServiceCollection()
            .AddSingleton<IPathValidatorService>(new NeverBypassPathValidator())
            .BuildServiceProvider();
    }

    private static async Task<JsonDocument> ReadJsonBodyAsync(HttpResponse response)
    {
        response.Body.Position = 0;
        using var reader = new StreamReader(response.Body, leaveOpen: true);
        var raw = await reader.ReadToEndAsync();
        return JsonDocument.Parse(raw);
    }

    /// <summary>
    /// TC-11：Bearer 攜帶過期 JWE 呼叫受保護 API /api/protected，應回傳 HTTP 401 與 ResponseEntity(header.code == "SSO-003")，不執行 302 重導向。
    /// </summary>
    [Fact]
    public async Task TC11_InvokeAsync_BearerExpiredTokenOnApiPath_Returns401WithSso003()
    {
        var nextCalled = false;
        var tokenService = new FakeTokenService
        {
            ValidateHandler = _ => throw new GDException(SsoProxyCode.TokenExpired)
        };
        var middleware = new GlobalDefenseMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            new DummyRedisDatabase(),
            tokenService,
            BuildConfig());

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/protected";
        context.Request.Headers.Authorization = "Bearer expired.jwe.token.here.tag";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.True(string.IsNullOrEmpty(context.Response.Headers.Location.ToString()));

        using var doc = await ReadJsonBodyAsync(context.Response);
        Assert.Equal(SsoProxyCode.TokenExpired.Code, doc.RootElement.GetProperty("header").GetProperty("code").GetString());
    }

    /// <summary>
    /// TC-12：API / AJAX 請求（/api/data 或 Accept: application/json）缺少 sso_token 但帶有 sso_refresh_token，不走 3B 自動續期，直接回傳 401 + SSO-003。
    /// </summary>
    [Theory]
    [InlineData("/api/data", "text/html")]
    [InlineData("/etreasury/orders", "application/json")]
    public async Task TC12_InvokeAsync_ApiOrAjaxMissingAccessCookieWithRefreshCookie_Returns401WithSso003WithoutAutoRefresh(
        string path,
        string acceptHeader)
    {
        var nextCalled = false;
        var tokenService = new FakeTokenService();
        var middleware = new GlobalDefenseMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            new DummyRedisDatabase(),
            tokenService,
            BuildConfig());

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = path;
        context.Request.Headers.Accept = acceptHeader;
        context.Request.Headers.Cookie = "sso_refresh_token=valid-refresh-cookie";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(0, tokenService.RefreshCallCount);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);

        using var doc = await ReadJsonBodyAsync(context.Response);
        Assert.Equal(SsoProxyCode.TokenExpired.Code, doc.RootElement.GetProperty("header").GetProperty("code").GetString());
    }

    /// <summary>
    /// TC-13：API 請求同時缺少 Authorization、sso_token 與 sso_refresh_token，應回傳 HTTP 401 與 header.code == "99-003"。
    /// </summary>
    [Fact]
    public async Task TC13_InvokeAsync_ApiRequestWithNoCredentials_Returns401WithUnauthorizedCode()
    {
        var nextCalled = false;
        var middleware = new GlobalDefenseMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            new DummyRedisDatabase(),
            new FakeTokenService(),
            BuildConfig());

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/protected";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);

        using var doc = await ReadJsonBodyAsync(context.Response);
        Assert.Equal(GDExCode.Unauthorized.Code, doc.RootElement.GetProperty("header").GetProperty("code").GetString());
    }

    /// <summary>
    /// TC-14：瀏覽器整頁 GET（Accept: text/html）於 sso_token 缺失或過期但有有效 sso_refresh_token 時，
    /// 應走子模式 3B 現場續期：下發新雙 Cookie、設 no-store、注入 X-User-Info、改寫請求 sso_token、剝離 sso_refresh_token 並呼叫 _next。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TC14_InvokeAsync_BrowserNavigationWithExpiredOrMissingAccessCookie_Performs3BInlineRefresh(bool includeExpiredAccessCookie)
    {
        var nextCalled = false;
        string? downstreamCookie = null;
        string? downstreamUserInfo = null;
        var downstreamHasAuthHeader = true;

        var tokenService = new FakeTokenService
        {
            ValidateHandler = _ => throw new GDException(SsoProxyCode.TokenExpired),
            RefreshHandler = refreshToken => Task.FromResult(new TokenPairResult
            {
                AccessToken = "new-access-jwe-token",
                AccessExpiresInMinutes = 30,
                AccessExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(30),
                RefreshToken = "new-refresh-opaque-token",
                RefreshExpiresInMinutes = 450,
                RefreshExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(450),
                FamilyId = "fam-3b-01",
                Idno = "Y789000130",
                UserJson = "[{\"ID\":\"Y789000130\"}]"
            })
        };

        var middleware = new GlobalDefenseMiddleware(
            ctx =>
            {
                nextCalled = true;
                downstreamCookie = ctx.Request.Headers.Cookie.ToString();
                downstreamUserInfo = ctx.Request.Headers["X-User-Info"].ToString();
                downstreamHasAuthHeader = ctx.Request.Headers.ContainsKey("Authorization");
                return Task.CompletedTask;
            },
            new DummyRedisDatabase(),
            tokenService,
            BuildConfig());

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("test3.gd.com");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/etreasury/index";
        context.Request.Headers.Accept = "text/html,application/xhtml+xml";
        context.Request.Headers.Cookie = includeExpiredAccessCookie
            ? "sso_token=expired-access; sso_antiforgery=af1; sso_refresh_token=old-refresh-token"
            : "sso_antiforgery=af1; sso_refresh_token=old-refresh-token";

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(1, tokenService.RefreshCallCount);
        Assert.Equal("old-refresh-token", tokenService.LastRefreshToken);
        Assert.False(downstreamHasAuthHeader);
        Assert.Equal("[{\"ID\":\"Y789000130\"}]", downstreamUserInfo);

        // 下游請求 Cookie 應包含新 sso_token 與既有其他 Cookie，且完全不包含 sso_refresh_token
        Assert.NotNull(downstreamCookie);
        Assert.Contains("sso_token=new-access-jwe-token", downstreamCookie!, StringComparison.Ordinal);
        Assert.Contains("sso_antiforgery=af1", downstreamCookie!, StringComparison.Ordinal);
        Assert.DoesNotContain("sso_refresh_token", downstreamCookie!, StringComparison.OrdinalIgnoreCase);

        // 回應標頭應包含新雙 Set-Cookie 與 Cache-Control: no-store / Pragma: no-cache
        var setCookies = context.Response.Headers.SetCookie.ToString();
        Assert.Contains("sso_token=new-access-jwe-token", setCookies, StringComparison.Ordinal);
        Assert.Contains("sso_refresh_token=new-refresh-opaque-token", setCookies, StringComparison.Ordinal);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal("no-cache", context.Response.Headers.Pragma.ToString());
    }

    /// <summary>
    /// TC-15：瀏覽器攜帶有效 sso_token 與 sso_refresh_token（含 __Host- 前綴）正常訪問下游網頁時，
    /// 轉發至 _next 前必須徹底剝離所有 Refresh Cookie。
    /// </summary>
    [Fact]
    public async Task TC15_InvokeAsync_AuthenticatedBrowserRequest_StripsRefreshCookiesBeforeForwarding()
    {
        var nextCalled = false;
        string? downstreamCookie = null;

        var tokenService = new FakeTokenService
        {
            ValidateHandler = _ => Task.FromResult<string?>("[{\"ID\":\"Y789000130\"}]")
        };

        var middleware = new GlobalDefenseMiddleware(
            ctx =>
            {
                nextCalled = true;
                downstreamCookie = ctx.Request.Headers.Cookie.ToString();
                return Task.CompletedTask;
            },
            new DummyRedisDatabase(),
            tokenService,
            BuildConfig());

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Scheme = "https";
        context.Request.IsHttps = true;
        context.Request.Host = new HostString("test1.gd.com");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/dashboard";
        context.Request.Headers.Accept = "text/html";
        context.Request.Headers.Cookie =
            "sso_token=valid-access; sso_refresh_token=secret-refresh; __Host-sso_refresh_token=host-refresh; theme=dark";

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.NotNull(downstreamCookie);
        Assert.Contains("sso_token=valid-access", downstreamCookie!, StringComparison.Ordinal);
        Assert.Contains("theme=dark", downstreamCookie!, StringComparison.Ordinal);
        Assert.DoesNotContain("sso_refresh_token", downstreamCookie!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("__Host-sso_refresh_token", downstreamCookie!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// TC-16：瀏覽器整頁 GET 觸發 3B 續期，但 RefreshTokenAsync 失敗時，應清除雙 Cookie 並 302 Redirect 至 /Home/SsoLogin?returnUrl=...。
    /// </summary>
    [Fact]
    public async Task TC16_InvokeAsync_Browser3BRefreshFails_DeletesBothCookiesAndRedirectsToSsoLogin()
    {
        var nextCalled = false;
        var tokenService = new FakeTokenService
        {
            RefreshHandler = _ => throw new GDException(SsoProxyCode.TokenExpired)
        };

        var middleware = new GlobalDefenseMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            new DummyRedisDatabase(),
            tokenService,
            BuildConfig());

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("test1.gd.com");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/etreasury/index";
        context.Request.QueryString = new QueryString("?tab=1");
        context.Request.Headers.Accept = "text/html";
        context.Request.Headers.Cookie = "sso_refresh_token=expired-refresh-token";

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(1, tokenService.RefreshCallCount);
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/Home/SsoLogin?returnUrl=%2Fetreasury%2Findex%3Ftab%3D1", context.Response.Headers.Location.ToString());

        var setCookies = context.Response.Headers.SetCookie.ToString();
        Assert.Contains("sso_token=;", setCookies, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sso_refresh_token=;", setCookies, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class NeverBypassPathValidator : IPathValidatorService
    {
        public bool IsBypassable(string requestPath) => false;
    }

    private sealed class FakeTokenService : ITokenService
    {
        public Func<string?, Task<string?>>? ValidateHandler { get; set; }
        public Func<string, Task<TokenPairResult>>? RefreshHandler { get; set; }
        public int RefreshCallCount { get; private set; }
        public string? LastRefreshToken { get; private set; }

        public Task<string?> ValidateTokenAsync(string? authHeader)
            => ValidateHandler is not null ? ValidateHandler(authHeader) : Task.FromResult<string?>(null);

        public Task<TokenPairResult> RefreshTokenAsync(string refreshToken)
        {
            RefreshCallCount++;
            LastRefreshToken = refreshToken;
            return RefreshHandler is not null
                ? RefreshHandler(refreshToken)
                : Task.FromResult(new TokenPairResult());
        }

        public bool CheckJWEToken(string token) => false;
        public Task AddTokenAsync(string token, string userJson, TimeSpan? expiry = null) => Task.CompletedTask;
        public Task<bool> RemoveTokenAsync(string token) => Task.FromResult(false);
        public string GenerateJweToken(params string[] idno) => string.Empty;
        public Task<OnlineTokenPageResult> GetOnlineIdnosAsync(string? idnoKeyword = null, int page = 1, int pageSize = 100)
            => Task.FromResult(new OnlineTokenPageResult());
        public Task<RevokeIdnoTokensResult> RevokeTokensByIdnoAsync(string idno)
            => Task.FromResult(new RevokeIdnoTokensResult());
        public Task<RevokeSingleTokenResult> RevokeSingleTokenAsync(string token)
            => Task.FromResult(new RevokeSingleTokenResult());
        public Task<TokenPairResult> IssueTokenPairAsync(string idno, string userJson)
            => Task.FromResult(new TokenPairResult());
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
        public Task<string[]> SortedSetRangeByScoreDescendingAsync(string key, double minScore = double.NegativeInfinity, double maxScore = double.PositiveInfinity)
            => Task.FromResult(Array.Empty<string>());
    }
}
