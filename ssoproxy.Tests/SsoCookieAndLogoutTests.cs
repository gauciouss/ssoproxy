using gd.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using ssoproxy.Controllers;
using ssoproxy.Models;
using ssoproxy.Services.Auth;
using Xunit;

namespace ssoproxy.Tests;

public class SsoCookieAndLogoutTests
{
    private static IConfiguration BuildConfiguration(Dictionary<string, string?>? values = null)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(values ?? new Dictionary<string, string?>())
            .Build();
    }

    private static DefaultHttpContext CreateHttpContext(string host = "test1.gd.com", bool isHttps = true, string? cookieHeader = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Host = new HostString(host);
        context.Request.Scheme = isHttps ? "https" : "http";
        if (!string.IsNullOrWhiteSpace(cookieHeader))
        {
            context.Request.Headers.Cookie = cookieHeader;
        }

        return context;
    }

    [Fact]
    public void AppendTokenCookie_DefaultProductionHttps_UsesHostPrefixWithoutDomain()
    {
        var service = new SsoCookieService(BuildConfiguration(), new FakeWebHostEnvironment(Environments.Production));
        var context = CreateHttpContext("test1.gd.com", isHttps: true);

        service.AppendTokenCookie(context, "sample-jwe-token", 30);

        var setCookie = context.Response.Headers.SetCookie.ToString();
        Assert.Contains($"{SsoCookieService.HostPrefixedCookieName}=sample-jwe-token", setCookie);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolveCookieDomain_WhenUnlistedBroadDomainConfigured_FallsBackToHostOnly()
    {
        var config = BuildConfiguration(new Dictionary<string, string?>
        {
            ["SsoCookieDomain"] = ".gd.com"
        });
        var service = new SsoCookieService(config, new FakeWebHostEnvironment(Environments.Production));
        var context = CreateHttpContext("test1.gd.com", isHttps: true);

        var resolvedDomain = service.ResolveCookieDomain(context);
        var cookieName = service.GetEffectiveCookieName(context);

        Assert.Null(resolvedDomain);
        Assert.Equal(SsoCookieService.HostPrefixedCookieName, cookieName);
    }

    [Fact]
    public void ResolveCookieDomain_WhenAllowlistedDomainMatchesHost_ReturnsNormalizedDomain()
    {
        var config = BuildConfiguration(new Dictionary<string, string?>
        {
            ["SsoCookieDomain"] = ".app.gd.com",
            ["Security:AllowedCookieDomains:0"] = "app.gd.com"
        });
        var service = new SsoCookieService(config, new FakeWebHostEnvironment(Environments.Production));
        var context = CreateHttpContext("portal.app.gd.com", isHttps: true);

        var resolvedDomain = service.ResolveCookieDomain(context);
        var cookieName = service.GetEffectiveCookieName(context);

        Assert.Equal("app.gd.com", resolvedDomain);
        Assert.Equal(SsoCookieService.StandardCookieName, cookieName);
    }

    [Fact]
    public async Task AuthController_Logout_WithHostPrefixedCookie_RemovesRedisTokenAndDeletesBrowserCookies()
    {
        var tokenService = new FakeTokenService();
        var loginService = new FakeLoginService();
        var cookieService = new SsoCookieService(BuildConfiguration(), new FakeWebHostEnvironment(Environments.Production));

        var controller = new AuthController(tokenService, loginService, cookieService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = CreateHttpContext(
                    host: "test1.gd.com",
                    isHttps: true,
                    cookieHeader: $"{SsoCookieService.HostPrefixedCookieName}=active-token-123")
            }
        };

        var response = await controller.Logout();

        Assert.Equal(GDExCode.Success.Code, response.Header.Code);
        Assert.Equal("active-token-123", tokenService.LastRemovedToken);

        var setCookies = controller.Response.Headers.SetCookie.ToArray();
        Assert.Contains(setCookies, header =>
            header is not null &&
            header.StartsWith($"{SsoCookieService.HostPrefixedCookieName}=;", StringComparison.Ordinal) &&
            header.Contains("expires=", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(setCookies, header =>
            header is not null &&
            header.StartsWith($"{SsoCookieService.StandardCookieName}=;", StringComparison.Ordinal) &&
            header.Contains("expires=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AuthController_Logout_WithBearerHeader_StillDeletesBrowserCookie()
    {
        var tokenService = new FakeTokenService();
        var loginService = new FakeLoginService();
        var cookieService = new SsoCookieService(BuildConfiguration(), new FakeWebHostEnvironment(Environments.Development));

        var httpContext = CreateHttpContext(host: "test1.gd.com", isHttps: false);
        httpContext.Request.Headers.Authorization = "Bearer bearer-token-456";

        var controller = new AuthController(tokenService, loginService, cookieService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext
            }
        };

        var response = await controller.Logout();

        Assert.Equal(GDExCode.Success.Code, response.Header.Code);
        Assert.Equal("bearer-token-456", tokenService.LastRemovedToken);

        var setCookies = controller.Response.Headers.SetCookie.ToArray();
        Assert.Contains(setCookies, header =>
            header is not null &&
            header.StartsWith($"{SsoCookieService.StandardCookieName}=;", StringComparison.Ordinal) &&
            header.Contains("expires=", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FakeWebHostEnvironment : IWebHostEnvironment
    {
        public FakeWebHostEnvironment(string environmentName)
        {
            EnvironmentName = environmentName;
        }

        public string WebRootPath { get; set; } = string.Empty;

        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();

        public string ApplicationName { get; set; } = "ssoproxy";

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();

        public string ContentRootPath { get; set; } = string.Empty;

        public string EnvironmentName { get; set; }
    }

    private sealed class FakeTokenService : ITokenService
    {
        public string? LastRemovedToken { get; private set; }

        public Task<string?> ValidateTokenAsync(string? authHeader) => Task.FromResult<string?>(null);

        public bool CheckJWEToken(string token) => true;

        public Task AddTokenAsync(string token, string userJson, TimeSpan? expiry = null) => Task.CompletedTask;

        public Task<bool> RemoveTokenAsync(string token)
        {
            LastRemovedToken = token;
            return Task.FromResult(true);
        }

        public string GenerateJweToken(params string[] idno) => "mock-token";

        public Task<OnlineTokenPageResult> GetOnlineIdnosAsync(string? idnoKeyword = null, int page = 1, int pageSize = 100)
            => Task.FromResult(new OnlineTokenPageResult());

        public Task<RevokeIdnoTokensResult> RevokeTokensByIdnoAsync(string idno)
            => Task.FromResult(new RevokeIdnoTokensResult());

        public Task<RevokeSingleTokenResult> RevokeSingleTokenAsync(string token)
            => Task.FromResult(new RevokeSingleTokenResult());
    }

    private sealed class FakeLoginService : ILoginService
    {
        public Task<LoginResult> AuthenticateAsync(string username, string password)
            => Task.FromResult(new LoginResult());
    }
}
