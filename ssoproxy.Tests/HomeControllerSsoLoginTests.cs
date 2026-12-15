using gd.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using ssoproxy.Controllers;
using ssoproxy.Core;
using ssoproxy.Models;
using ssoproxy.Services.Auth;
using Xunit;

namespace ssoproxy.Tests;

public sealed class HomeControllerSsoLoginTests
{
    private static HomeController CreateHomeController(
        ICaptchaService captchaService,
        ILoginService loginService,
        IConfiguration? configuration = null)
    {
        var httpContext = new DefaultHttpContext();
        var config = configuration ?? new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CaptchaService:PublicGeneratePath"] = "/captcha/api/v1/challenges",
                ["CaptchaService:AppId"] = "ssoproxy",
                ["CaptchaService:Scene"] = "login",
                ["Security:RequireSecureCookie"] = "false"
            })
            .Build();

        return new HomeController(
            loginService,
            config,
            new StubTokenService(),
            new StubWebHostEnvironment(),
            captchaService)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider())
        };
    }

    [Fact]
    public void TC23_SsoLogin_PopulatesPublicCaptchaMetadataWithoutBackendGenerateCall()
    {
        var loginService = new RecordingLoginService();
        var captchaService = new DelegateCaptchaService((_, _, _) => throw new InvalidOperationException("Should not be called on GET"));
        var controller = CreateHomeController(captchaService, loginService);

        var result = Assert.IsType<ViewResult>(controller.SsoLogin("/app/dashboard"));

        Assert.Equal("/app/dashboard", result.ViewData["ReturnUrl"]);
        Assert.Equal("/captcha/api/v1/challenges", result.ViewData["CaptchaEndpoint"]);
        Assert.Equal("ssoproxy", result.ViewData["CaptchaAppId"]);
        Assert.Equal("login", result.ViewData["CaptchaScene"]);
    }

    [Fact]
    public async Task TC24_SubmitSsoLogin_WhenCaptchaServiceUnavailable_FailsClosedWithoutAuthenticating()
    {
        var loginService = new RecordingLoginService();
        var captchaService = new DelegateCaptchaService((_, _, _) =>
            throw new GDException(SsoProxyCode.CaptchaServiceUnavailable));
        var controller = CreateHomeController(captchaService, loginService);

        var result = Assert.IsType<RedirectToActionResult>(
            await controller.SubmitSsoLogin("Y789000130", "0000", "0123456789abcdef0123456789abcdef", "7K9P", "/app"));

        Assert.Equal("SsoLogin", result.ActionName);
        Assert.Equal(0, loginService.AuthenticateCallCount);
        Assert.Equal("驗證碼服務暫時無法使用，請稍後再試！", controller.TempData["ErrorMessage"]);
        Assert.False(controller.Response.Headers.ContainsKey("Set-Cookie"));
    }

    [Fact]
    public async Task SubmitSsoLogin_WhenCaptchaInvalid_RedirectsWithoutAuthenticating()
    {
        var loginService = new RecordingLoginService();
        var captchaService = new DelegateCaptchaService((_, _, _) => Task.FromResult(false));
        var controller = CreateHomeController(captchaService, loginService);

        var result = Assert.IsType<RedirectToActionResult>(
            await controller.SubmitSsoLogin("Y789000130", "0000", "0123456789abcdef0123456789abcdef", "WRONG", "/app"));

        Assert.Equal("SsoLogin", result.ActionName);
        Assert.Equal(0, loginService.AuthenticateCallCount);
        Assert.Equal("圖形驗證碼錯誤或已過期，請重新輸入！", controller.TempData["ErrorMessage"]);
    }

    [Fact]
    public async Task SubmitSsoLogin_WhenCaptchaValid_AuthenticatesAndSetsCookie()
    {
        var loginService = new RecordingLoginService();
        var captchaService = new DelegateCaptchaService((_, _, _) => Task.FromResult(true));
        var controller = CreateHomeController(captchaService, loginService);

        var result = Assert.IsType<RedirectResult>(
            await controller.SubmitSsoLogin("Y789000130", "0000", "0123456789abcdef0123456789abcdef", "7K9P", "/app"));

        Assert.Equal("/app", result.Url);
        Assert.Equal(1, loginService.AuthenticateCallCount);
        Assert.True(controller.Response.Headers.ContainsKey("Set-Cookie"));
    }

    private sealed class DelegateCaptchaService : ICaptchaService
    {
        private readonly Func<string?, string?, CancellationToken, Task<bool>> _handler;

        public DelegateCaptchaService(Func<string?, string?, CancellationToken, Task<bool>> handler)
        {
            _handler = handler;
        }

        public Task<bool> ValidateAsync(string? captchaId, string? userInput, CancellationToken ct = default)
            => _handler(captchaId, userInput, ct);
    }

    private sealed class RecordingLoginService : ILoginService
    {
        public int AuthenticateCallCount { get; private set; }

        public Task<LoginResult> AuthenticateAsync(string idno, string password)
        {
            AuthenticateCallCount++;
            return Task.FromResult(new LoginResult
            {
                Success = true,
                Token = "mock.jwe.token.value.tag",
                ExpiresInMinutes = 30
            });
        }
    }

    private sealed class StubTokenService : ITokenService
    {
        public Task<string?> ValidateTokenAsync(string? authHeader) => Task.FromResult<string?>(null);
        public bool CheckJWEToken(string token) => false;
        public Task AddTokenAsync(string token, string userJson, TimeSpan? expiry = null) => Task.CompletedTask;
        public Task<bool> RemoveTokenAsync(string token) => Task.FromResult(true);
        public string GenerateJweToken(params string[] idno) => "token";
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
            => Task.FromResult(true);
        public Task<bool> RevokeSessionByRefreshTokenAsync(string refreshToken)
            => Task.FromResult(true);
    }

    private sealed class StubWebHostEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "ssoproxy";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private IDictionary<string, object> _data = new Dictionary<string, object>();
        public IDictionary<string, object> LoadTempData(HttpContext context) => _data;
        public void SaveTempData(HttpContext context, IDictionary<string, object> values)
            => _data = new Dictionary<string, object>(values);
    }
}
