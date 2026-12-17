using System.Text.Json;
using gd.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ssoproxy.Controllers;
using ssoproxy.Core;
using ssoproxy.Middleware;
using ssoproxy.Models;
using ssoproxy.Repository.Proxy;
using ssoproxy.Repository.Redis;
using ssoproxy.Services.Auth;
using Xunit;
using Yarp.ReverseProxy.Configuration;

namespace ssoproxy.Tests;

public class RouteAuthPolicyMiddlewareTests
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
            .AddSingleton<IPathValidatorService>(new PathValidatorService(new ConfigurationBuilder().Build()))
            .AddSingleton<IRouteAuthPolicyService, RouteAuthPolicyService>()
            .BuildServiceProvider();
    }

    private static Endpoint CreateYarpRouteEndpoint(
        string routeId,
        bool? requireToken = null,
        string? bypassPathPatterns = null)
    {
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (requireToken.HasValue)
        {
            metadata[ReverseProxySqlConfigLoader.RequireTokenMetadataKey] = requireToken.Value ? bool.TrueString : bool.FalseString;
        }

        if (bypassPathPatterns is not null)
        {
            metadata[ReverseProxySqlConfigLoader.BypassPathPatternsMetadataKey] = bypassPathPatterns;
        }

        var routeConfig = new RouteConfig
        {
            RouteId = routeId,
            ClusterId = "target-cluster",
            Match = new RouteMatch { Path = "/{**catch-all}" },
            Metadata = metadata
        };

        return new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(routeConfig),
            routeId);
    }

    [Fact]
    public async Task InvokeAsync_DefaultProtectedRouteWithoutToken_RedirectsBrowserAndRejectsApi()
    {
        var nextCalled = false;
        var middleware = new GlobalDefenseMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new DummyRedisDatabase(),
            new StubTokenService(),
            BuildConfig());

        using var services = BuildServices();

        var browserContext = new DefaultHttpContext { RequestServices = services };
        browserContext.Request.Method = HttpMethods.Get;
        browserContext.Request.Host = new HostString("test1.gd.com");
        browserContext.Request.Path = "/dashboard";
        browserContext.Request.Headers.Accept = "text/html";
        browserContext.SetEndpoint(CreateYarpRouteEndpoint("test1-route"));

        await middleware.InvokeAsync(browserContext);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status302Found, browserContext.Response.StatusCode);
        Assert.StartsWith("/Home/SsoLogin", browserContext.Response.Headers.Location.ToString(), StringComparison.Ordinal);

        var apiContext = new DefaultHttpContext { RequestServices = services };
        apiContext.Request.Method = HttpMethods.Get;
        apiContext.Request.Host = new HostString("test1.gd.com");
        apiContext.Request.Path = "/api/orders";
        apiContext.Request.Headers.Accept = "application/json";
        apiContext.Response.Body = new MemoryStream();
        apiContext.SetEndpoint(CreateYarpRouteEndpoint("test1-route"));

        await middleware.InvokeAsync(apiContext);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status401Unauthorized, apiContext.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_NoYarpEndpointMatched_DefaultsToProtectedFailClosed()
    {
        var nextCalled = false;
        var middleware = new GlobalDefenseMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new DummyRedisDatabase(),
            new StubTokenService(),
            BuildConfig());

        using var services = BuildServices();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/protected-without-endpoint";
        context.Request.Headers.Accept = "text/html";

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.StartsWith("/Home/SsoLogin", context.Response.Headers.Location.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_WhenRequireTokenIsFalse_AllowsWithoutTokenAndStripsSpoofedHeaders()
    {
        var nextCalled = false;
        string? downstreamUserInfo = null;
        string? downstreamCookie = null;

        var middleware = new GlobalDefenseMiddleware(
            ctx =>
            {
                nextCalled = true;
                downstreamUserInfo = ctx.Request.Headers["X-User-Info"].FirstOrDefault();
                downstreamCookie = ctx.Request.Headers.Cookie.ToString();
                return Task.CompletedTask;
            },
            new DummyRedisDatabase(),
            new StubTokenService(),
            BuildConfig());

        using var services = BuildServices();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = HttpMethods.Get;
        context.Request.Host = new HostString("public.gd.com");
        context.Request.Path = "/landing";
        context.Request.Headers.Accept = "text/html";
        context.Request.Headers["X-User-Info"] = "[{\"ID\":\"SPOOFED\"}]";
        context.Request.Headers.Cookie = "sso_refresh_token=secret-refresh; theme=dark";
        context.SetEndpoint(CreateYarpRouteEndpoint("public-route", requireToken: false));

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Null(downstreamUserInfo);
        Assert.Equal("theme=dark", downstreamCookie);
        Assert.True(string.IsNullOrEmpty(context.Response.Headers.Location.ToString()));
    }

    [Fact]
    public async Task AuthMe_OnPublicDomain_AllowsBearerAndCookieTokenThroughMiddlewareWithoutStrippingAuth()
    {
        var validator = new PathValidatorService(new ConfigurationBuilder().Build());
        Assert.True(validator.IsBypassable("/api/auth/Me"));
        Assert.True(validator.IsBypassable("/api/auth/me"));

        var controllerExecuted = false;
        var tokenService = new StubTokenService
        {
            ValidateHandler = authHeader =>
            {
                if (string.Equals(authHeader, "Bearer valid-token", StringComparison.Ordinal))
                {
                    return Task.FromResult<string?>("{\"ID\":\"A123456789\"}");
                }

                throw new GDException(SsoProxyCode.InvalidToken);
            }
        };

        var controller = new AuthController(tokenService, new StubLoginService(), BuildConfig())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        var middleware = new GlobalDefenseMiddleware(
            async ctx =>
            {
                controller.ControllerContext.HttpContext = ctx;
                var entity = await controller.Me();
                controllerExecuted = true;
                await ctx.Response.WriteAsJsonAsync(entity);
            },
            new DummyRedisDatabase(),
            tokenService,
            BuildConfig());

        using var services = BuildServices();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = HttpMethods.Get;
        context.Request.Host = new HostString("public.gd.com");
        context.Request.Path = "/api/auth/Me";
        context.Request.Headers.Authorization = "Bearer valid-token";
        context.Response.Body = new MemoryStream();
        context.SetEndpoint(CreateYarpRouteEndpoint("public-route", requireToken: false));

        await middleware.InvokeAsync(context);

        Assert.True(controllerExecuted);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);

        context.Response.Body.Position = 0;
        using var doc = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(GDExCode.Success.Code, doc.RootElement.GetProperty("header").GetProperty("code").GetString());
        Assert.Equal("A123456789", doc.RootElement.GetProperty("body").GetProperty("ID").GetString());
    }

    [Fact]
    public async Task InvokeAsync_ProtectedRouteWithBypassPatterns_AllowsMatchedAndBlocksUnmatched()
    {
        var middleware = new GlobalDefenseMiddleware(
            ctx =>
            {
                ctx.Items["nextCalled"] = true;
                return Task.CompletedTask;
            },
            new DummyRedisDatabase(),
            new StubTokenService(),
            BuildConfig());

        using var services = BuildServices();
        const string patterns = "^/public/.*$\n^/news/\\d+$";

        // 1. 命中第一條 Regex（不分大小寫）且清除偽造標頭
        var publicCtx = new DefaultHttpContext { RequestServices = services };
        publicCtx.Request.Method = HttpMethods.Get;
        publicCtx.Request.Host = new HostString("test1.gd.com");
        publicCtx.Request.Path = "/PUBLIC/about";
        publicCtx.Request.Headers.Accept = "text/html";
        publicCtx.Request.Headers["X-User-Info"] = "{\"ID\":\"SPOOF\"}";
        publicCtx.Request.Headers.Cookie = "sso_refresh_token=r1; lang=zh-TW";
        publicCtx.SetEndpoint(CreateYarpRouteEndpoint("test1-route", requireToken: true, bypassPathPatterns: patterns));

        await middleware.InvokeAsync(publicCtx);

        Assert.True(publicCtx.Items["nextCalled"] as bool?);
        Assert.False(publicCtx.Request.Headers.ContainsKey("X-User-Info"));
        Assert.Equal("lang=zh-TW", publicCtx.Request.Headers.Cookie.ToString());

        // 2. 命中第二條 Regex
        var newsCtx = new DefaultHttpContext { RequestServices = services };
        newsCtx.Request.Method = HttpMethods.Get;
        newsCtx.Request.Host = new HostString("test1.gd.com");
        newsCtx.Request.Path = "/news/12345";
        newsCtx.Request.Headers.Accept = "text/html";
        newsCtx.SetEndpoint(CreateYarpRouteEndpoint("test1-route", requireToken: true, bypassPathPatterns: patterns));

        await middleware.InvokeAsync(newsCtx);
        Assert.True(newsCtx.Items["nextCalled"] as bool?);

        // 3. 未命中 Pattern 的同一網域路徑仍受保護
        var adminCtx = new DefaultHttpContext { RequestServices = services };
        adminCtx.Request.Method = HttpMethods.Get;
        adminCtx.Request.Host = new HostString("test1.gd.com");
        adminCtx.Request.Path = "/admin/settings";
        adminCtx.Request.Headers.Accept = "text/html";
        adminCtx.SetEndpoint(CreateYarpRouteEndpoint("test1-route", requireToken: true, bypassPathPatterns: patterns));

        await middleware.InvokeAsync(adminCtx);
        Assert.Null(adminCtx.Items["nextCalled"]);
        Assert.Equal(StatusCodes.Status302Found, adminCtx.Response.StatusCode);

        // 4. 其他網域的 Route 不受 test1-route 的 pattern 影響
        var domainBCtx = new DefaultHttpContext { RequestServices = services };
        domainBCtx.Request.Method = HttpMethods.Get;
        domainBCtx.Request.Host = new HostString("test2.gd.com");
        domainBCtx.Request.Path = "/news/12345";
        domainBCtx.Request.Headers.Accept = "text/html";
        domainBCtx.SetEndpoint(CreateYarpRouteEndpoint("test2-route", requireToken: true, bypassPathPatterns: null));

        await middleware.InvokeAsync(domainBCtx);
        Assert.Null(domainBCtx.Items["nextCalled"]);
        Assert.Equal(StatusCodes.Status302Found, domainBCtx.Response.StatusCode);
    }

    [Fact]
    public async Task InvokeAsync_InvalidRegexInMetadata_IsSkippedFailClosed()
    {
        var nextCalled = false;
        var middleware = new GlobalDefenseMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new DummyRedisDatabase(),
            new StubTokenService(),
            BuildConfig());

        using var services = BuildServices();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/public/test";
        context.Request.Headers.Accept = "text/html";
        context.SetEndpoint(CreateYarpRouteEndpoint("broken-route", requireToken: true, bypassPathPatterns: "[unclosed"));

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
    }

    [Fact]
    public void ValidatePatterns_ReturnsErrorsForInvalidRegexLinesOnly()
    {
        var service = new RouteAuthPolicyService();

        Assert.Empty(service.ValidatePatterns(null));
        Assert.Empty(service.ValidatePatterns("   \n\n"));
        Assert.Empty(service.ValidatePatterns("^/public/.*$\n^/health$"));

        var errors = service.ValidatePatterns("^/ok$\n[unclosed\n^/also-ok$");
        var error = Assert.Single(errors);
        Assert.Contains("第 2 行", error, StringComparison.Ordinal);
    }

    private sealed class StubTokenService : ITokenService
    {
        public Func<string?, Task<string?>>? ValidateHandler { get; set; }

        public Task<string?> ValidateTokenAsync(string? authHeader)
            => ValidateHandler is not null
                ? ValidateHandler(authHeader)
                : Task.FromResult<string?>(null);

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

    private sealed class StubLoginService : ILoginService
    {
        public Task<LoginResult> AuthenticateAsync(string username, string password)
            => Task.FromResult(new LoginResult());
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
