using System.Reflection;
using gd.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using ssoproxy.Controllers;
using ssoproxy.Models;
using ssoproxy.Services.Auth;
using Xunit;

namespace ssoproxy.Tests;

public class A01OpenRedirectAndCsrfTests
{
    [Theory]
    [InlineData("/", "/")]
    [InlineData("/dashboard", "/dashboard")]
    [InlineData("/app/detail?id=1&tab=2", "/app/detail?id=1&tab=2")]
    [InlineData("  /app/home  ", "/app/home")]
    public void NormalizeReturnUrl_ValidLocalRelativePaths_PreservesPath(string input, string expected)
    {
        var controller = CreateHomeController();

        var actual = controller.NormalizeReturnUrl(input);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://evil.com")]
    [InlineData("https://evil.com/path")]
    [InlineData("//evil.com")]
    [InlineData("///evil.com")]
    [InlineData("/\\evil.com")]
    [InlineData("/\\evil.com/a")]
    [InlineData("\\evil.com")]
    [InlineData("evil.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("~/dashboard")]
    [InlineData("/app\r\nSet-Cookie: a=b")]
    [InlineData("/app\0")]
    public void NormalizeReturnUrl_DangerousOrExternalUrls_FallsBackToRoot(string? maliciousInput)
    {
        var controller = CreateHomeController();

        var actual = controller.NormalizeReturnUrl(maliciousInput);

        Assert.Equal("/", actual);
    }

    [Fact]
    public void NormalizeReturnUrl_WhenUrlHelperRejectsPath_FallsBackToRoot()
    {
        var controller = CreateHomeController(urlHelper: new RejectingUrlHelper());

        var actual = controller.NormalizeReturnUrl("/custom-path");

        Assert.Equal("/", actual);
    }

    [Theory]
    [InlineData("//evil.com")]
    [InlineData("/\\evil.com")]
    [InlineData("https://evil.com/phish")]
    public async Task HomeController_SsoLoginSubmitAndLogout_BlocksOpenRedirect(string maliciousReturnUrl)
    {
        var controller = CreateHomeController();

        var loginView = Assert.IsType<ViewResult>(controller.SsoLogin(maliciousReturnUrl));
        Assert.Equal("/", loginView.ViewData["ReturnUrl"]);

        var submitRedirect = Assert.IsType<RedirectResult>(
            await controller.SubmitSsoLogin("Y789000130", "0000", "0123456789abcdef0123456789abcdef", "ABCD", maliciousReturnUrl));
        Assert.Equal("/", submitRedirect.Url);

        await controller.Logout(maliciousReturnUrl);
        Assert.Equal("/", controller.Response.Headers.Location.ToString());
    }

    [Fact]
    public void HomeController_PostActions_HaveValidateAntiForgeryTokenAttribute()
    {
        var submitMethod = typeof(HomeController).GetMethod(nameof(HomeController.SubmitSsoLogin));
        var logoutMethod = typeof(HomeController).GetMethod(nameof(HomeController.Logout));

        Assert.NotNull(submitMethod);
        Assert.NotNull(logoutMethod);
        Assert.NotNull(submitMethod!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        Assert.NotNull(logoutMethod!.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public void SsoLoginView_ContainsAntiForgeryTokenHelper()
    {
        var viewPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..",
            "ssoproxy", "Views", "Home", "SsoLogin.cshtml"));

        var content = File.ReadAllText(viewPath);

        Assert.Contains("@Html.AntiForgeryToken()", content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuthController_CookieLogout_WithSameOriginHeader_Succeeds()
    {
        var tokenService = new RecordingTokenService();
        var controller = CreateAuthController(tokenService);
        controller.Request.Scheme = "https";
        controller.Request.Host = new HostString("test1.gd.com");
        controller.Request.IsHttps = true;
        controller.Request.Headers.Cookie = "sso_token=cookie-jwe-token";
        controller.Request.Headers.Origin = "https://test1.gd.com";

        var result = await controller.Logout();

        Assert.Equal(StatusCodes.Status200OK, controller.Response.StatusCode);
        Assert.Equal(GDExCode.Success.Code, result.Header.Code);
        Assert.Equal(1, tokenService.RemoveCallCount);
        Assert.Equal("cookie-jwe-token", tokenService.LastRemovedToken);
    }

    [Fact]
    public async Task AuthController_CookieLogout_WithSameOriginReferer_Succeeds()
    {
        var tokenService = new RecordingTokenService();
        var controller = CreateAuthController(tokenService);
        controller.Request.Scheme = "https";
        controller.Request.Host = new HostString("test1.gd.com");
        controller.Request.IsHttps = true;
        controller.Request.Headers.Cookie = "sso_token=cookie-jwe-token";
        controller.Request.Headers.Referer = "https://test1.gd.com/app/home";

        var result = await controller.Logout();

        Assert.Equal(StatusCodes.Status200OK, controller.Response.StatusCode);
        Assert.Equal(GDExCode.Success.Code, result.Header.Code);
        Assert.Equal(1, tokenService.RemoveCallCount);
    }

    [Theory]
    [InlineData("https://evil.com", null, null)]
    [InlineData("null", null, null)]
    [InlineData(null, null, null)]
    [InlineData("https://test1.gd.com", null, "cross-site")]
    [InlineData("http://test1.gd.com", null, null)]
    public async Task AuthController_CookieLogout_CrossSiteMissingOrDowngradedOrigin_Returns403WithoutRevoking(
        string? origin,
        string? referer,
        string? secFetchSite)
    {
        var tokenService = new RecordingTokenService();
        var controller = CreateAuthController(tokenService);
        controller.Request.Scheme = "https";
        controller.Request.Host = new HostString("test1.gd.com");
        controller.Request.IsHttps = true;
        controller.Request.Headers.Cookie = "sso_token=cookie-jwe-token";

        if (origin is not null)
        {
            controller.Request.Headers.Origin = origin;
        }

        if (referer is not null)
        {
            controller.Request.Headers.Referer = referer;
        }

        if (secFetchSite is not null)
        {
            controller.Request.Headers["Sec-Fetch-Site"] = secFetchSite;
        }

        var result = await controller.Logout();

        Assert.Equal(StatusCodes.Status403Forbidden, controller.Response.StatusCode);
        Assert.Equal(GDExCode.Forbidden.Code, result.Header.Code);
        Assert.Equal(0, tokenService.RemoveCallCount);
    }

    [Fact]
    public async Task AuthController_BearerLogout_WithoutOriginOrReferer_Succeeds()
    {
        var tokenService = new RecordingTokenService();
        var controller = CreateAuthController(tokenService);
        controller.Request.Scheme = "https";
        controller.Request.Host = new HostString("test1.gd.com");
        controller.Request.IsHttps = true;
        controller.Request.Headers.Authorization = "Bearer native-app-token";

        var result = await controller.Logout();

        Assert.Equal(StatusCodes.Status200OK, controller.Response.StatusCode);
        Assert.Equal(GDExCode.Success.Code, result.Header.Code);
        Assert.Equal(1, tokenService.RemoveCallCount);
        Assert.Equal("native-app-token", tokenService.LastRemovedToken);
    }

    [Fact]
    public void CookieCsrfValidator_ConfiguredAllowedOrigins_AllowsListedAndRejectsUnlisted()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:AllowedCsrfOrigins:0"] = "https://portal.gd.com"
            })
            .Build();

        var allowedContext = new DefaultHttpContext();
        allowedContext.Request.Scheme = "https";
        allowedContext.Request.Host = new HostString("sso.gd.com");
        allowedContext.Request.IsHttps = true;
        allowedContext.Request.Headers.Origin = "https://portal.gd.com";

        var deniedContext = new DefaultHttpContext();
        deniedContext.Request.Scheme = "https";
        deniedContext.Request.Host = new HostString("sso.gd.com");
        deniedContext.Request.IsHttps = true;
        deniedContext.Request.Headers.Origin = "https://other.gd.com";

        Assert.True(CookieCsrfValidator.IsSameOriginRequest(allowedContext.Request, config));
        Assert.False(CookieCsrfValidator.IsSameOriginRequest(deniedContext.Request, config));
    }

    private static HomeController CreateHomeController(IUrlHelper? urlHelper = null)
    {
        var httpContext = new DefaultHttpContext();
        var config = new ConfigurationBuilder().Build();
        var controller = new HomeController(
            new StubLoginService(),
            config,
            new RecordingTokenService(),
            new StubWebHostEnvironment(),
            new AlwaysValidCaptchaService())
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider()),
            Url = urlHelper ?? new LocalUrlHelper()
        };

        return controller;
    }

    private static AuthController CreateAuthController(ITokenService tokenService, IConfiguration? configuration = null)
    {
        var httpContext = new DefaultHttpContext();
        return new AuthController(tokenService, new StubLoginService(), configuration ?? new ConfigurationBuilder().Build())
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private sealed class LocalUrlHelper : IUrlHelper
    {
        public ActionContext ActionContext => new();
        public string? Action(UrlActionContext actionContext) => "/";
        public string? Content(string? contentPath) => contentPath;
        public string? Link(string? routeName, object? values) => "/";
        public string? RouteUrl(UrlRouteContext routeContext) => "/";

        public bool IsLocalUrl(string? url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return false;
            }

            if (url[0] == '/')
            {
                if (url.Length == 1)
                {
                    return true;
                }

                return url[1] != '/' && url[1] != '\\';
            }

            return false;
        }
    }

    private sealed class RejectingUrlHelper : IUrlHelper
    {
        public ActionContext ActionContext => new();
        public string? Action(UrlActionContext actionContext) => "/";
        public string? Content(string? contentPath) => contentPath;
        public string? Link(string? routeName, object? values) => "/";
        public string? RouteUrl(UrlRouteContext routeContext) => "/";
        public bool IsLocalUrl(string? url) => false;
    }

    private sealed class AlwaysValidCaptchaService : ICaptchaService
    {
        public Task<bool> ValidateAsync(string? captchaId, string? userInput, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    private sealed class StubLoginService : ILoginService
    {
        public Task<LoginResult> AuthenticateAsync(string idno, string password)
            => Task.FromResult(new LoginResult
            {
                Success = true,
                Token = "test.jwe.token.value.tag",
                Idno = idno,
                ExpiresInMinutes = 30
            });
    }

    private sealed class RecordingTokenService : ITokenService
    {
        public int RemoveCallCount { get; private set; }
        public string? LastRemovedToken { get; private set; }

        public Task<string?> ValidateTokenAsync(string? authHeader) => Task.FromResult<string?>(null);
        public bool CheckJWEToken(string token) => false;
        public Task AddTokenAsync(string token, string userJson, TimeSpan? expiry = null) => Task.CompletedTask;

        public Task<bool> RemoveTokenAsync(string token)
        {
            RemoveCallCount++;
            LastRemovedToken = token;
            return Task.FromResult(true);
        }

        public string GenerateJweToken(params string[] idno) => string.Empty;
        public Task<OnlineTokenPageResult> GetOnlineIdnosAsync(string? idnoKeyword = null, int page = 1, int pageSize = 100)
            => Task.FromResult(new OnlineTokenPageResult());
        public Task<RevokeIdnoTokensResult> RevokeTokensByIdnoAsync(string idno)
            => Task.FromResult(new RevokeIdnoTokensResult());
        public Task<RevokeSingleTokenResult> RevokeSingleTokenAsync(string token)
            => Task.FromResult(new RevokeSingleTokenResult());
        public Task<TokenPairResult> IssueTokenPairAsync(string idno, string userJson)
            => Task.FromResult(new TokenPairResult());
        public Task<TokenPairResult> RefreshTokenAsync(string refreshToken)
            => Task.FromResult(new TokenPairResult());

        public Task<bool> RevokeSessionByAccessTokenAsync(string accessToken)
        {
            RemoveCallCount++;
            LastRemovedToken = accessToken;
            return Task.FromResult(true);
        }

        public Task<bool> RevokeSessionByRefreshTokenAsync(string refreshToken)
        {
            RemoveCallCount++;
            LastRemovedToken = refreshToken;
            return Task.FromResult(true);
        }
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

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
