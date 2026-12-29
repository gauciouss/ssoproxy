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

public class HeaderToCookieBridgeMiddlewareTests
{
    private const string TestJweSecret = "TestSuperSecretKeyForJweAes256Gcm32Bytes!!";

    private static IConfiguration BuildConfig(Dictionary<string, string?>? overrides = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Security:RequireSecureCookie"] = "false",
            ["Jwe:Secret"] = TestJweSecret,
            ["Jwe:KeyId"] = "v1",
            ["Jwe:TokenExpiryMinutes"] = "30",
            ["Jwe:RefreshTokenExpiryMinutes"] = "480",
            ["Jwe:RefreshGraceWindowSeconds"] = "10"
        };

        if (overrides is not null)
        {
            foreach (var kv in overrides)
            {
                settings[kv.Key] = kv.Value;
            }
        }

        return new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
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
    /// TC-16：瀏覽器整頁 GET 導覽 test3.gd.com 攜帶 Authorization: Bearer 時，應寫入 HttpOnly sso_token Cookie、
    /// 套用 Cache-Control: no-store、注入 X-User-Info、移除 Authorization 並將 sso_token 寫入下游請求 Cookie。
    /// </summary>
    [Fact]
    public async Task TC16_InvokeAsync_BearerHtmlNavigationToTest3_BridgesHeaderToCookieAndForwards()
    {
        var expectedExpiry = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var nextCalled = false;
        string? downstreamUserInfo = null;
        string? downstreamCookie = null;
        var downstreamHasAuthHeader = true;

        var tokenService = new StubBridgeTokenService
        {
            ValidateHandler = _ => Task.FromResult<string?>("[{\"ID\":\"Y789000130\"}]"),
            TryGetExpiryHandler = (string _, out DateTimeOffset expiry) =>
            {
                expiry = expectedExpiry;
                return true;
            }
        };

        var middleware = new GlobalDefenseMiddleware(
            ctx =>
            {
                nextCalled = true;
                downstreamUserInfo = ctx.Request.Headers["X-User-Info"].ToString();
                downstreamCookie = ctx.Request.Headers.Cookie.ToString();
                downstreamHasAuthHeader = ctx.Request.Headers.ContainsKey("Authorization");
                return Task.CompletedTask;
            },
            new LocalInMemoryRedisDatabase(),
            tokenService,
            BuildConfig());

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("test3.gd.com");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/etreasury/index";
        context.Request.Headers.Accept = "text/html,application/xhtml+xml";
        context.Request.Headers.Authorization = "Bearer valid.jwe.token.here.tag";

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.False(downstreamHasAuthHeader);
        Assert.Equal("[{\"ID\":\"Y789000130\"}]", downstreamUserInfo);
        Assert.Equal("sso_token=valid.jwe.token.here.tag", downstreamCookie);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());

        var setCookie = context.Response.Headers.SetCookie.ToString();
        Assert.Contains("sso_token=valid.jwe.token.here.tag;", setCookie, StringComparison.Ordinal);
        Assert.Contains("path=/", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("expires=Wed, 30 Dec 2026 12:00:00 GMT", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// TC-17：Android WebView 導覽（X-Requested-With 為 App Package Name 且 Accept 含 text/html）仍應執行 Header-to-Cookie 橋接。
    /// </summary>
    [Fact]
    public async Task TC17_InvokeAsync_AndroidWebViewPackageHeaderWithHtmlAccept_BridgesHeaderToCookie()
    {
        var nextCalled = false;
        string? downstreamCookie = null;

        var tokenService = new StubBridgeTokenService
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
            new LocalInMemoryRedisDatabase(),
            tokenService,
            BuildConfig());

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("test3.gd.com");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/etreasury/index";
        context.Request.Headers.Accept = "text/html";
        context.Request.Headers["X-Requested-With"] = "com.company.mobileapp";
        context.Request.Headers.Authorization = "Bearer webview.jwe.token";

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal("sso_token=webview.jwe.token", downstreamCookie);
        Assert.Contains("sso_token=webview.jwe.token;", context.Response.Headers.SetCookie.ToString(), StringComparison.Ordinal);
    }

    /// <summary>
    /// TC-18：若請求帶有舊 sso_token、其他帳號殘留之 sso_refresh_token 與非認證 Cookie（theme=dark），
    /// 橋接新 Bearer Token 時應刪除殘留 Refresh Cookie、覆寫為新 sso_token、保留 theme=dark 並剝離下游 Refresh Cookie。
    /// </summary>
    [Fact]
    public async Task TC18_InvokeAsync_BearerNavigationWithStaleCookies_DeletesRefreshAndRewritesAccessCookie()
    {
        var nextCalled = false;
        string? downstreamCookie = null;

        var tokenService = new StubBridgeTokenService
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
            new LocalInMemoryRedisDatabase(),
            tokenService,
            BuildConfig());

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("test3.gd.com");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/etreasury/index";
        context.Request.Headers.Accept = "text/html";
        context.Request.Headers.Cookie = "sso_token=stale-old; sso_refresh_token=other-user-refresh; theme=dark";
        context.Request.Headers.Authorization = "Bearer new.bearer.token";

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal("theme=dark; sso_token=new.bearer.token", downstreamCookie);
        Assert.DoesNotContain("sso_refresh_token", downstreamCookie, StringComparison.OrdinalIgnoreCase);

        var setCookies = context.Response.Headers.SetCookie.ToArray();
        Assert.Contains(setCookies, c => c is not null &&
                                         c.Contains("sso_refresh_token=;", StringComparison.Ordinal) &&
                                         c.Contains("expires=Thu, 01 Jan 1970 00:00:00 GMT", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(setCookies, c => c is not null && c.Contains("sso_token=new.bearer.token;", StringComparison.Ordinal));
    }

    /// <summary>
    /// TC-19：API、AJAX（XMLHttpRequest / Sec-Fetch-Mode: fetch / Accept: application/json）與非 GET 請求攜帶 Bearer 時，
    /// 絕不觸發 Header-to-Cookie 橋接。
    /// </summary>
    [Theory]
    [InlineData("GET", "/api/Mgr/tokens", "text/html", null, null)]
    [InlineData("GET", "/etreasury/orders", "application/json", null, null)]
    [InlineData("GET", "/etreasury/index", "text/html", "fetch", null)]
    [InlineData("GET", "/etreasury/index", "text/html", null, "XMLHttpRequest")]
    [InlineData("POST", "/etreasury/index", "text/html", null, null)]
    public async Task TC19_InvokeAsync_ApiAjaxOrNonGetWithBearer_DoesNotBridgeToCookie(
        string method,
        string path,
        string accept,
        string? secFetchMode,
        string? xRequestedWith)
    {
        var nextCalled = false;
        string? downstreamCookie = null;

        var tokenService = new StubBridgeTokenService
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
            new LocalInMemoryRedisDatabase(),
            tokenService,
            BuildConfig());

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("test3.gd.com");
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.Headers.Accept = accept;
        context.Request.Headers.Authorization = "Bearer api.bearer.token";
        if (!string.IsNullOrEmpty(secFetchMode))
        {
            context.Request.Headers["Sec-Fetch-Mode"] = secFetchMode;
        }
        if (!string.IsNullOrEmpty(xRequestedWith))
        {
            context.Request.Headers["X-Requested-With"] = xRequestedWith;
        }

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Empty(context.Response.Headers.SetCookie.ToArray());
        Assert.True(string.IsNullOrEmpty(downstreamCookie));
    }

    /// <summary>
    /// TC-20：當 Security:EnableHeaderToCookieBridge 設定為 false 時，整頁 Bearer 導覽不應寫入 sso_token Cookie。
    /// </summary>
    [Fact]
    public async Task TC20_InvokeAsync_WhenBridgeDisabled_DoesNotSetCookieOrInjectDownstreamCookie()
    {
        var nextCalled = false;
        string? downstreamCookie = null;
        string? downstreamUserInfo = null;
        var downstreamHasAuthHeader = true;

        var tokenService = new StubBridgeTokenService
        {
            ValidateHandler = _ => Task.FromResult<string?>("[{\"ID\":\"Y789000130\"}]")
        };

        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Security:EnableHeaderToCookieBridge"] = "false"
        });

        var middleware = new GlobalDefenseMiddleware(
            ctx =>
            {
                nextCalled = true;
                downstreamCookie = ctx.Request.Headers.Cookie.ToString();
                downstreamUserInfo = ctx.Request.Headers["X-User-Info"].ToString();
                downstreamHasAuthHeader = ctx.Request.Headers.ContainsKey("Authorization");
                return Task.CompletedTask;
            },
            new LocalInMemoryRedisDatabase(),
            tokenService,
            config);

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("test3.gd.com");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/etreasury/index";
        context.Request.Headers.Accept = "text/html";
        context.Request.Headers.Authorization = "Bearer valid.bearer.token";

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.False(downstreamHasAuthHeader);
        Assert.Equal("[{\"ID\":\"Y789000130\"}]", downstreamUserInfo);
        Assert.True(string.IsNullOrEmpty(downstreamCookie));
        Assert.Empty(context.Response.Headers.SetCookie.ToArray());
    }

    /// <summary>
    /// TC-21：Bearer 導覽攜帶已撤銷（SSO-001）或已過期（SSO-003）Token 時，回傳 401 並禁止寫入任何 Cookie。
    /// </summary>
    [Theory]
    [InlineData("SSO-001")]
    [InlineData("SSO-003")]
    public async Task TC21_InvokeAsync_BearerHtmlNavigationWithInvalidOrExpiredToken_Returns401WithoutCookie(string expectedCode)
    {
        var nextCalled = false;
        var exToThrow = expectedCode == SsoProxyCode.TokenExpired.Code
            ? new GDException(SsoProxyCode.TokenExpired)
            : new GDException(SsoProxyCode.InvalidToken);

        var tokenService = new StubBridgeTokenService
        {
            ValidateHandler = _ => throw exToThrow
        };

        var middleware = new GlobalDefenseMiddleware(
            _ => { nextCalled = true; return Task.CompletedTask; },
            new LocalInMemoryRedisDatabase(),
            tokenService,
            BuildConfig());

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("test3.gd.com");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/etreasury/index";
        context.Request.Headers.Accept = "text/html";
        context.Request.Headers.Authorization = "Bearer rejected.token";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Empty(context.Response.Headers.SetCookie.ToArray());

        using var doc = await ReadJsonBodyAsync(context.Response);
        Assert.Equal(expectedCode, doc.RootElement.GetProperty("header").GetProperty("code").GetString());
    }

    /// <summary>
    /// TC-22：HTTPS 且啟用 UseHostPrefixCookie（無 SsoCookieDomain）時，應橋接寫入 __Host-sso_token Cookie 並同步改寫下游標頭。
    /// </summary>
    [Fact]
    public async Task TC22_InvokeAsync_HttpsWithHostPrefixEnabled_BridgesToHostPrefixCookie()
    {
        var nextCalled = false;
        string? downstreamCookie = null;

        var tokenService = new StubBridgeTokenService
        {
            ValidateHandler = _ => Task.FromResult<string?>("[{\"ID\":\"Y789000130\"}]")
        };

        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Security:RequireSecureCookie"] = "true",
            ["Security:UseHostPrefixCookie"] = "true"
        });

        var middleware = new GlobalDefenseMiddleware(
            ctx =>
            {
                nextCalled = true;
                downstreamCookie = ctx.Request.Headers.Cookie.ToString();
                return Task.CompletedTask;
            },
            new LocalInMemoryRedisDatabase(),
            tokenService,
            config);

        var context = new DefaultHttpContext { RequestServices = BuildServices() };
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("test3.gd.com");
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/etreasury/index";
        context.Request.Headers.Accept = "text/html";
        context.Request.Headers.Authorization = "Bearer host.prefix.token";

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal("__Host-sso_token=host.prefix.token", downstreamCookie);

        var setCookie = context.Response.Headers.SetCookie.ToString();
        Assert.Contains("__Host-sso_token=host.prefix.token;", setCookie, StringComparison.Ordinal);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// TC-24：結合真實 TokenService 與記憶體版 Redis 驗證 UC-05 與後台撤銷（BR-07）之端到端一致性：
    /// 簽發雙憑證 -> Bearer 導向 test3.gd.com 橋接 Cookie 成功 -> 依 idno 撤銷 -> Bearer 回 401 且橋接 Cookie 導回登入頁。
    /// </summary>
    [Fact]
    public async Task TC24_EndToEndBridgeWithRealTokenService_RevokedByIdnoImmediatelyRejectsBearerAndBridgedCookie()
    {
        var redisDb = new LocalInMemoryRedisDatabase();
        var config = BuildConfig();
        var tokenService = new TokenService(redisDb, config);

        var pair = await tokenService.IssueTokenPairAsync("Y789000130", "[{\"ID\":\"Y789000130\"}]");
        Assert.False(string.IsNullOrWhiteSpace(pair.AccessToken));

        var firstNextCalled = false;
        string? bridgedDownstreamCookie = null;
        var middleware = new GlobalDefenseMiddleware(
            ctx =>
            {
                firstNextCalled = true;
                bridgedDownstreamCookie = ctx.Request.Headers.Cookie.ToString();
                return Task.CompletedTask;
            },
            redisDb,
            tokenService,
            config);

        var firstContext = new DefaultHttpContext { RequestServices = BuildServices() };
        firstContext.Request.Scheme = "http";
        firstContext.Request.Host = new HostString("test3.gd.com");
        firstContext.Request.Method = HttpMethods.Get;
        firstContext.Request.Path = "/etreasury/index";
        firstContext.Request.Headers.Accept = "text/html";
        firstContext.Request.Headers.Authorization = $"Bearer {pair.AccessToken}";

        await middleware.InvokeAsync(firstContext);

        Assert.True(firstNextCalled);
        Assert.Equal($"sso_token={pair.AccessToken}", bridgedDownstreamCookie);

        // 模擬管理後台執行 UC-02 強制撤銷該 idno 所有 Token
        var revokeResult = await tokenService.RevokeTokensByIdnoAsync("Y789000130");
        Assert.Equal(1, revokeResult.RevokedCount);

        // 1. 以原本 Bearer Header 再次存取 test3.gd.com 應回 401 (SSO-001)
        var bearerRetryNextCalled = false;
        var bearerMiddleware = new GlobalDefenseMiddleware(
            _ => { bearerRetryNextCalled = true; return Task.CompletedTask; },
            redisDb,
            tokenService,
            config);

        var bearerRetryContext = new DefaultHttpContext { RequestServices = BuildServices() };
        bearerRetryContext.Request.Scheme = "http";
        bearerRetryContext.Request.Host = new HostString("test3.gd.com");
        bearerRetryContext.Request.Method = HttpMethods.Get;
        bearerRetryContext.Request.Path = "/etreasury/index";
        bearerRetryContext.Request.Headers.Accept = "text/html";
        bearerRetryContext.Request.Headers.Authorization = $"Bearer {pair.AccessToken}";
        bearerRetryContext.Response.Body = new MemoryStream();

        await bearerMiddleware.InvokeAsync(bearerRetryContext);

        Assert.False(bearerRetryNextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, bearerRetryContext.Response.StatusCode);
        using var bearerDoc = await ReadJsonBodyAsync(bearerRetryContext.Response);
        Assert.Equal(SsoProxyCode.InvalidToken.Code, bearerDoc.RootElement.GetProperty("header").GetProperty("code").GetString());

        // 2. 以橋接取得的 sso_token Cookie 再次整頁存取 test3.gd.com 應被導向 /Home/SsoLogin
        var cookieRetryNextCalled = false;
        var cookieMiddleware = new GlobalDefenseMiddleware(
            _ => { cookieRetryNextCalled = true; return Task.CompletedTask; },
            redisDb,
            tokenService,
            config);

        var cookieRetryContext = new DefaultHttpContext { RequestServices = BuildServices() };
        cookieRetryContext.Request.Scheme = "http";
        cookieRetryContext.Request.Host = new HostString("test3.gd.com");
        cookieRetryContext.Request.Method = HttpMethods.Get;
        cookieRetryContext.Request.Path = "/etreasury/index";
        cookieRetryContext.Request.Headers.Accept = "text/html";
        cookieRetryContext.Request.Headers.Cookie = $"sso_token={pair.AccessToken}";

        await cookieMiddleware.InvokeAsync(cookieRetryContext);

        Assert.False(cookieRetryNextCalled);
        Assert.Equal(StatusCodes.Status302Found, cookieRetryContext.Response.StatusCode);
        Assert.StartsWith("/Home/SsoLogin?returnUrl=", cookieRetryContext.Response.Headers.Location.ToString(), StringComparison.Ordinal);
    }

    private sealed class NeverBypassPathValidator : IPathValidatorService
    {
        public bool IsBypassable(string path) => false;
    }

    private sealed class StubBridgeTokenService : ITokenService
    {
        public Func<string?, Task<string?>> ValidateHandler { get; init; } = _ => Task.FromResult<string?>(null);

        public delegate bool TryGetExpiryDelegate(string token, out DateTimeOffset expiresAtUtc);

        public TryGetExpiryDelegate? TryGetExpiryHandler { get; init; }

        public Task<string?> ValidateTokenAsync(string? authHeader) => ValidateHandler(authHeader);

        public bool TryGetTokenExpiryUtc(string token, out DateTimeOffset expiresAtUtc)
        {
            if (TryGetExpiryHandler is not null)
            {
                return TryGetExpiryHandler(token, out expiresAtUtc);
            }

            expiresAtUtc = default;
            return false;
        }

        public bool CheckJWEToken(string token) => false;

        public Task AddTokenAsync(string token, string userJson, TimeSpan? expiry = null) => Task.CompletedTask;

        public Task<bool> RemoveTokenAsync(string token) => Task.FromResult(true);

        public string GenerateJweToken(params string[] idno) => string.Empty;

        public Task<OnlineTokenPageResult> GetOnlineIdnosAsync(string? idnoKeyword = null, int page = 1, int pageSize = 100) =>
            Task.FromResult(new OnlineTokenPageResult());

        public Task<RevokeIdnoTokensResult> RevokeTokensByIdnoAsync(string idno) =>
            Task.FromResult(new RevokeIdnoTokensResult());

        public Task<RevokeSingleTokenResult> RevokeSingleTokenAsync(string token) =>
            Task.FromResult(new RevokeSingleTokenResult());

        public Task<TokenPairResult> IssueTokenPairAsync(string idno, string userJson) =>
            Task.FromResult(new TokenPairResult());

        public Task<TokenPairResult> RefreshTokenAsync(string refreshToken) =>
            Task.FromResult(new TokenPairResult());

        public Task<bool> RevokeSessionByAccessTokenAsync(string accessToken) => Task.FromResult(true);

        public Task<bool> RevokeSessionByRefreshTokenAsync(string refreshToken) => Task.FromResult(true);
    }

    private sealed class LocalInMemoryRedisDatabase : IRedisDatabase
    {
        private readonly Dictionary<string, string> _strings = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _sets = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, double>> _sortedSets = new(StringComparer.Ordinal);

        public Task<string?> GetStringAsync(string key)
        {
            _strings.TryGetValue(key, out var val);
            return Task.FromResult(val);
        }

        public Task<string?> GetDeleteStringAsync(string key)
        {
            if (_strings.TryGetValue(key, out var val))
            {
                _strings.Remove(key);
                return Task.FromResult<string?>(val);
            }

            return Task.FromResult<string?>(null);
        }

        public Task SetStringAsync(string key, string value, TimeSpan? expiry = null)
        {
            _strings[key] = value;
            return Task.CompletedTask;
        }

        public Task<bool> RemoveAsync(string key)
        {
            var removed = _strings.Remove(key) | _sets.Remove(key) | _sortedSets.Remove(key);
            return Task.FromResult(removed);
        }

        public Task<bool> KeyExistsAsync(string key)
        {
            return Task.FromResult(_strings.ContainsKey(key) || _sets.ContainsKey(key) || _sortedSets.ContainsKey(key));
        }

        public Task<bool> KeyExpireAsync(string key, TimeSpan expiry) => Task.FromResult(_strings.ContainsKey(key) || _sets.ContainsKey(key));

        public Task<TimeSpan?> GetTimeToLiveAsync(string key) =>
            Task.FromResult<TimeSpan?>(_strings.ContainsKey(key) ? TimeSpan.FromMinutes(30) : null);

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
            if (!_sortedSets.TryGetValue(key, out var zset))
            {
                return Task.FromResult(Array.Empty<string>());
            }

            var ordered = zset
                .Where(kv => kv.Value >= minScore && kv.Value <= maxScore)
                .OrderByDescending(kv => kv.Value)
                .Select(kv => kv.Key)
                .ToArray();

            return Task.FromResult(ordered);
        }
    }
}
