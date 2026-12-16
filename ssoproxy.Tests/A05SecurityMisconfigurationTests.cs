using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ssoproxy.Controllers;
using ssoproxy.Models;
using ssoproxy.Middleware;
using ssoproxy.Repository.Proxy;
using ssoproxy.Repository.Redis;
using ssoproxy.Services.Auth;
using ssoproxy.Services.Proxy;
using Xunit;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Model;

namespace ssoproxy.Tests;

public class A05SecurityMisconfigurationTests
{
    private static string RepoRoot => Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", ".."));

    [Fact]
    public async Task SecurityHeadersMiddleware_AddsRequiredSecurityHeadersWithoutUnsafeInlineScript()
    {
        var middleware = new SecurityHeadersMiddleware(
            next: _ => Task.CompletedTask,
            configuration: new ConfigurationBuilder().Build());

        var (context, responseFeature) = CreateHttpContextWithOnStartingSupport();
        context.Response.Headers["Server"] = "Kestrel";
        context.Response.Headers["X-Powered-By"] = "ASP.NET";

        await middleware.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();

        var headers = context.Response.Headers;
        Assert.False(headers.ContainsKey("Server"));
        Assert.False(headers.ContainsKey("X-Powered-By"));
        Assert.Equal("nosniff", headers["X-Content-Type-Options"].ToString());
        Assert.Equal("DENY", headers["X-Frame-Options"].ToString());
        Assert.Equal("strict-origin-when-cross-origin", headers["Referrer-Policy"].ToString());
        Assert.False(string.IsNullOrWhiteSpace(headers["Permissions-Policy"].ToString()));

        var csp = headers["Content-Security-Policy"].ToString();
        Assert.Contains("script-src 'self'", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", csp, StringComparison.Ordinal);
        Assert.Contains("img-src 'self' data:", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecurityHeadersMiddleware_ProxiedRequest_UsesProxyCspWithoutBlockingInlineScripts()
    {
        var middleware = new SecurityHeadersMiddleware(
            next: _ => Task.CompletedTask,
            configuration: new ConfigurationBuilder().Build());

        var (context, responseFeature) = CreateHttpContextWithOnStartingSupport();
        context.Response.Headers["Server"] = "nginx";
        var routeModel = new RouteModel(
            new RouteConfig { RouteId = "test1-route", ClusterId = "target-web1" },
            new ClusterState("target-web1"),
            HttpTransformer.Default);
        context.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(routeModel),
            "yarp-test"));

        await middleware.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();

        var headers = context.Response.Headers;
        Assert.False(headers.ContainsKey("Server"));
        Assert.Equal("nosniff", headers["X-Content-Type-Options"].ToString());
        Assert.Equal("DENY", headers["X-Frame-Options"].ToString());

        var csp = headers["Content-Security-Policy"].ToString();
        Assert.Equal("frame-ancestors 'none'", csp);
        Assert.DoesNotContain("script-src", csp, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SecurityHeadersMiddleware_DoesNotOverwriteDownstreamCsp()
    {
        const string downstreamCsp = "default-src 'self' https://backend.gd.com";
        var middleware = new SecurityHeadersMiddleware(
            next: ctx =>
            {
                ctx.Response.Headers["Content-Security-Policy"] = downstreamCsp;
                return Task.CompletedTask;
            },
            configuration: new ConfigurationBuilder().Build());

        var (context, responseFeature) = CreateHttpContextWithOnStartingSupport();

        await middleware.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();

        Assert.Equal(downstreamCsp, context.Response.Headers["Content-Security-Policy"].ToString());
    }

    [Fact]
    public async Task SecurityHeadersMiddleware_SupportsConfigurationOverrides()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:Headers:XFrameOptions"] = "SAMEORIGIN",
                ["Security:Headers:ReferrerPolicy"] = "no-referrer"
            })
            .Build();

        var middleware = new SecurityHeadersMiddleware(_ => Task.CompletedTask, config);
        var (context, responseFeature) = CreateHttpContextWithOnStartingSupport();

        await middleware.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();

        Assert.Equal("SAMEORIGIN", context.Response.Headers["X-Frame-Options"].ToString());
        Assert.Equal("no-referrer", context.Response.Headers["Referrer-Policy"].ToString());
    }

    [Fact]
    public void SsoLoginView_UsesExternalScriptWithoutInlineScriptTag()
    {
        var viewContent = File.ReadAllText(Path.Combine(RepoRoot, "ssoproxy", "Views", "Home", "SsoLogin.cshtml"));
        var jsContent = File.ReadAllText(Path.Combine(RepoRoot, "ssoproxy", "wwwroot", "js", "sso-login.js"));

        Assert.Contains("~/js/sso-login.js", viewContent, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>\r\n", viewContent, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>\n", viewContent, StringComparison.Ordinal);
        Assert.Contains("refreshCaptcha", jsContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MgrController_Publish_WhenExceptionOccurs_ReturnsGenericMessageWithTraceId()
    {
        var httpContext = new DefaultHttpContext { TraceIdentifier = "trace-a05-test-001" };
        var controller = new MgrController(
            new ThrowingReverseProxyConfigDao("SQL login failed; password=supersecret"),
            new NoOpReverseProxyConfigService(),
            new StubTokenService())
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        var payload = new ReverseProxyConfigPayload
        {
            Clusters =
            [
                new ReverseProxyClusterModel { ClusterId = "c1", ClusterName = "c1", IsEnabled = true }
            ]
        };

        var actionResult = await controller.Publish(payload);
        var statusResult = Assert.IsType<ObjectResult>(actionResult.Result);
        Assert.Equal(StatusCodes.Status500InternalServerError, statusResult.StatusCode);

        var body = Assert.IsType<ReverseProxyPublishResponse>(statusResult.Value);
        Assert.False(body.Success);
        Assert.DoesNotContain("supersecret", body.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SQL login failed", body.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("trace-a05-test-001", body.TraceId);
    }

    [Fact]
    public void ErrorView_DoesNotContainDevelopmentModeHints()
    {
        var content = File.ReadAllText(Path.Combine(RepoRoot, "ssoproxy", "Views", "Shared", "Error.cshtml"));

        Assert.DoesNotContain("Development Mode", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ASPNETCORE_ENVIRONMENT", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Model.RequestId", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigurationAndContainerFiles_FollowHardenedDefaults()
    {
        var appSettingsRaw = File.ReadAllText(Path.Combine(RepoRoot, "ssoproxy", "appsettings.json"));
        using var appSettingsDoc = JsonDocument.Parse(appSettingsRaw);
        var allowedHosts = appSettingsDoc.RootElement.GetProperty("AllowedHosts").GetString();
        Assert.False(string.IsNullOrWhiteSpace(allowedHosts));
        Assert.NotEqual("*", allowedHosts);

        var proxyDockerfile = File.ReadAllText(Path.Combine(RepoRoot, "ssoproxy", "dockerfile"));
        Assert.Contains("USER $APP_UID", proxyDockerfile, StringComparison.Ordinal);
        Assert.Contains("EXPOSE 8080", proxyDockerfile, StringComparison.Ordinal);

        var mgrDockerfile = File.ReadAllText(Path.Combine(RepoRoot, "ssoproxymgr", "dockerfile"));
        Assert.Contains("USER $APP_UID", mgrDockerfile, StringComparison.Ordinal);
        Assert.Contains("EXPOSE 8080", mgrDockerfile, StringComparison.Ordinal);

        var nginxConf = File.ReadAllText(Path.Combine(RepoRoot, "f5-config", "f5-ltm.conf"));
        Assert.Contains("server_tokens off;", nginxConf, StringComparison.Ordinal);
        Assert.Contains("sso-poc-proxy1:8080", nginxConf, StringComparison.Ordinal);
        Assert.Contains("sso-poc-proxy2:8080", nginxConf, StringComparison.Ordinal);

        var composeRaw = File.ReadAllText(Path.Combine(RepoRoot, "docker-compose.yml"));
        Assert.DoesNotContain("ASPNETCORE_ENVIRONMENT: Development", composeRaw, StringComparison.Ordinal);
        Assert.Contains("ASPNETCORE_ENVIRONMENT: ${ASPNETCORE_ENVIRONMENT:-Production}", composeRaw, StringComparison.Ordinal);
        Assert.Contains("127.0.0.1:8080/health", composeRaw, StringComparison.Ordinal);
        Assert.Contains("ssoproxy-dp-keys:/app/dp-keys", composeRaw, StringComparison.Ordinal);
        Assert.DoesNotContain("./ssoproxy/keys:/app/dp-keys", composeRaw, StringComparison.Ordinal);
    }

    [Fact]
    public void PathValidatorService_AllowsHomeErrorWithoutAuthentication()
    {
        var validator = new PathValidatorService(new ConfigurationBuilder().Build());

        Assert.True(validator.IsBypassable("/Home/Error"));
        Assert.True(validator.IsBypassable("/home/error"));
    }

    [Fact]
    public async Task GlobalDefenseMiddleware_RedirectsGeneralErrorsToHomeError_WithoutLoopingOnHomeError()
    {
        var config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection()
            .AddSingleton<IPathValidatorService>(new ThrowingPathValidatorService())
            .BuildServiceProvider();

        var generalMiddleware = new GlobalDefenseMiddleware(
            _ => Task.CompletedTask,
            new DummyRedisDatabase(),
            new StubTokenService(),
            config);

        var generalContext = new DefaultHttpContext { RequestServices = services };
        generalContext.Request.Path = "/targetpage.html";
        await generalMiddleware.InvokeAsync(generalContext);
        Assert.Equal("/Home/Error", generalContext.Response.Headers.Location.ToString());

        var errorPageContext = new DefaultHttpContext { RequestServices = services };
        errorPageContext.Request.Path = "/Home/Error";
        errorPageContext.Response.Body = new MemoryStream();
        await generalMiddleware.InvokeAsync(errorPageContext);
        Assert.Equal(StatusCodes.Status500InternalServerError, errorPageContext.Response.StatusCode);
        Assert.True(string.IsNullOrEmpty(errorPageContext.Response.Headers.Location.ToString()));
    }

    [Fact]
    public void PathValidatorService_SupportsIndexedAndJsonStringWhitelistConfiguration()
    {
        var indexedConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SsoWhitelist:0"] = "^/target-web/health$"
            })
            .Build();
        var indexedValidator = new PathValidatorService(indexedConfig);
        Assert.True(indexedValidator.IsBypassable("/target-web/health"));
        Assert.False(indexedValidator.IsBypassable("/dashboard"));

        var jsonStringConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SsoWhitelist"] = "[\"^/target-web/health$\"]"
            })
            .Build();
        var jsonStringValidator = new PathValidatorService(jsonStringConfig);
        Assert.True(jsonStringValidator.IsBypassable("/target-web/health"));
        Assert.False(jsonStringValidator.IsBypassable("/dashboard"));
    }

    [Fact]
    public void Program_CallsUseRoutingAfterUseStaticFiles()
    {
        var programContent = File.ReadAllText(Path.Combine(RepoRoot, "ssoproxy", "Program.cs"));
        var staticFilesIndex = programContent.IndexOf("app.UseStaticFiles();", StringComparison.Ordinal);
        var routingIndex = programContent.IndexOf("app.UseRouting();", StringComparison.Ordinal);

        Assert.True(staticFilesIndex >= 0);
        Assert.True(routingIndex > staticFilesIndex);
    }

    [Fact]
    public void Program_SuppressesAntiforgeryDefaultXFrameOptionsHeader()
    {
        var programContent = File.ReadAllText(Path.Combine(RepoRoot, "ssoproxy", "Program.cs"));
        Assert.Contains("options.SuppressXFrameOptionsHeader = true;", programContent, StringComparison.Ordinal);
    }

    private static (DefaultHttpContext Context, TrackingHttpResponseFeature Feature) CreateHttpContextWithOnStartingSupport()
    {
        var context = new DefaultHttpContext();
        var originalFeature = context.Features.Get<IHttpResponseFeature>()!;
        var trackingFeature = new TrackingHttpResponseFeature(originalFeature);
        context.Features.Set<IHttpResponseFeature>(trackingFeature);
        return (context, trackingFeature);
    }

    private sealed class TrackingHttpResponseFeature : IHttpResponseFeature
    {
        private readonly IHttpResponseFeature _inner;
        private readonly List<(Func<object, Task> Callback, object State)> _onStartingCallbacks = [];

        public TrackingHttpResponseFeature(IHttpResponseFeature inner)
        {
            _inner = inner;
        }

        public int StatusCode { get => _inner.StatusCode; set => _inner.StatusCode = value; }
        public string? ReasonPhrase { get => _inner.ReasonPhrase; set => _inner.ReasonPhrase = value; }
        public IHeaderDictionary Headers { get => _inner.Headers; set => _inner.Headers = value; }
        public Stream Body { get => _inner.Body; set => _inner.Body = value; }
        public bool HasStarted => _inner.HasStarted;

        public void OnStarting(Func<object, Task> callback, object state)
        {
            _onStartingCallbacks.Add((callback, state));
        }

        public void OnCompleted(Func<object, Task> callback, object state)
        {
            _inner.OnCompleted(callback, state);
        }

        public async Task FireOnStartingAsync()
        {
            for (var i = _onStartingCallbacks.Count - 1; i >= 0; i--)
            {
                var (callback, state) = _onStartingCallbacks[i];
                await callback(state);
            }
        }
    }

    private sealed class ThrowingReverseProxyConfigDao : IReverseProxyConfigDao
    {
        private readonly string _errorMessage;

        public ThrowingReverseProxyConfigDao(string errorMessage)
        {
            _errorMessage = errorMessage;
        }

        public Task<List<ReverseProxyClusterRecord>> GetClustersAsync(bool includeDisabled = false) => Task.FromResult(new List<ReverseProxyClusterRecord>());
        public Task<ReverseProxyClusterRecord?> GetClusterAsync(string clusterId, bool includeDisabled = false) => Task.FromResult<ReverseProxyClusterRecord?>(null);
        public Task<int> SaveClusterAsync(ReverseProxyClusterRecord cluster) => throw new InvalidOperationException(_errorMessage);
        public Task<int> DeleteClusterAsync(string clusterId) => Task.FromResult(0);
        public Task<List<ReverseProxyRouteRecord>> GetRoutesAsync(bool includeDisabled = false) => Task.FromResult(new List<ReverseProxyRouteRecord>());
        public Task<ReverseProxyRouteRecord?> GetRouteAsync(string routeName, bool includeDisabled = false) => Task.FromResult<ReverseProxyRouteRecord?>(null);
        public Task<int> SaveRouteAsync(ReverseProxyRouteRecord route) => Task.FromResult(0);
        public Task<int> DeleteRouteAsync(string routeName) => Task.FromResult(0);
        public Task<List<ReverseProxyDestinationRecord>> GetDestinationsAsync(string? clusterId = null, bool includeDisabled = false) => Task.FromResult(new List<ReverseProxyDestinationRecord>());
        public Task<ReverseProxyDestinationRecord?> GetDestinationAsync(string clusterId, string destinationName, bool includeDisabled = false) => Task.FromResult<ReverseProxyDestinationRecord?>(null);
        public Task<int> SaveDestinationAsync(ReverseProxyDestinationRecord destination) => Task.FromResult(0);
        public Task<int> DeleteDestinationAsync(string clusterId, string destinationName) => Task.FromResult(0);
    }

    private sealed class NoOpReverseProxyConfigService : IReverseProxyConfigService
    {
        public Task<ReverseProxyRuntimeConfig?> InitializeFromDatabaseAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<ReverseProxyRuntimeConfig?>(null);
    }

    private sealed class StubTokenService : ITokenService
    {
        public Task<string?> ValidateTokenAsync(string? authHeader) => Task.FromResult<string?>(null);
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

    private sealed class ThrowingPathValidatorService : IPathValidatorService
    {
        public bool IsBypassable(string requestPath) => throw new InvalidOperationException("Simulated validator failure.");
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
