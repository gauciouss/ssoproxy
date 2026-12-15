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
using ssoproxy.Services.Auth;
using Xunit;

namespace ssoproxy.Tests;

public class AuthControllerRefreshTests
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    private static AuthController CreateController(
        ITokenService tokenService,
        ILoginService? loginService = null,
        IConfiguration? configuration = null)
    {
        var httpContext = new DefaultHttpContext();
        var config = configuration ?? new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:RequireSecureCookie"] = "false"
            })
            .Build();

        return new AuthController(
            tokenService,
            loginService ?? new StubLoginService(),
            config,
            new StubWebHostEnvironment())
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    /// <summary>
    /// TC-17：Bearer 模式呼叫 POST /api/auth/refresh，回傳 200 OK、ResponseEntity(00-000) 含新 token 與新 refreshToken，且含 Cache-Control: no-store。
    /// </summary>
    [Fact]
    public async Task TC17_Refresh_BearerMode_ReturnsNewTokenPairAndNoStoreHeaders()
    {
        var expiresAt = new DateTimeOffset(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);
        var tokenService = new FakeTokenService
        {
            RefreshHandler = _ => Task.FromResult(new TokenPairResult
            {
                AccessToken = "new-bearer-access-jwe",
                AccessExpiresInMinutes = 30,
                AccessExpiresAtUtc = expiresAt.AddMinutes(-450),
                RefreshToken = "new-bearer-refresh-opaque",
                RefreshExpiresInMinutes = 450,
                RefreshExpiresAtUtc = expiresAt,
                FamilyId = "fam-01",
                Idno = "Y789000130",
                UserJson = "{\"id\":\"Y789000130\"}"
            })
        };

        var controller = CreateController(tokenService);

        var response = await controller.Refresh(new RefreshTokenRequest { RefreshToken = "old-bearer-refresh" });

        Assert.Equal(StatusCodes.Status200OK, controller.Response.StatusCode);
        Assert.Equal(GDExCode.Success.Code, response.Header.Code);
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
        Assert.Equal("no-cache", controller.Response.Headers.Pragma.ToString());
        Assert.Equal(1, tokenService.RefreshCallCount);
        Assert.Equal("old-bearer-refresh", tokenService.LastRefreshToken);

        var json = JsonSerializer.Serialize(response, WebJsonOptions);
        using var doc = JsonDocument.Parse(json);
        var body = doc.RootElement.GetProperty("body");
        Assert.Equal("new-bearer-access-jwe", body.GetProperty("token").GetString());
        Assert.Equal("new-bearer-refresh-opaque", body.GetProperty("refreshToken").GetString());
        Assert.Equal(30, body.GetProperty("expiresInMinutes").GetInt32());
        Assert.Equal(450, body.GetProperty("refreshExpiresInMinutes").GetInt32());
    }

    /// <summary>
    /// TC-18：同源請求以 Cookie 模式呼叫 POST /api/auth/refresh，回傳 200 OK、寫入雙 Set-Cookie、no-store，且 JSON Body 不暴露明文 refreshToken。
    /// </summary>
    [Fact]
    public async Task TC18_Refresh_CookieModeSameOrigin_SetsBothCookiesAndOmitsRefreshTokenInBody()
    {
        var accessExpires = new DateTimeOffset(2026, 12, 15, 0, 30, 0, TimeSpan.Zero);
        var refreshExpires = new DateTimeOffset(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);
        var tokenService = new FakeTokenService
        {
            RefreshHandler = _ => Task.FromResult(new TokenPairResult
            {
                AccessToken = "new-cookie-access-jwe",
                AccessExpiresInMinutes = 30,
                AccessExpiresAtUtc = accessExpires,
                RefreshToken = "secret-cookie-refresh-value",
                RefreshExpiresInMinutes = 450,
                RefreshExpiresAtUtc = refreshExpires,
                FamilyId = "fam-02",
                Idno = "Y789000130",
                UserJson = "{\"id\":\"Y789000130\"}"
            })
        };

        var controller = CreateController(tokenService);
        controller.Request.Scheme = "https";
        controller.Request.IsHttps = true;
        controller.Request.Host = new HostString("test3.gd.com");
        controller.Request.Headers.Origin = "https://test3.gd.com";
        controller.Request.Headers.Cookie = "sso_refresh_token=old-cookie-refresh";

        var response = await controller.Refresh(request: null);

        Assert.Equal(StatusCodes.Status200OK, controller.Response.StatusCode);
        Assert.Equal(GDExCode.Success.Code, response.Header.Code);
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
        Assert.Equal("no-cache", controller.Response.Headers.Pragma.ToString());

        var setCookie = controller.Response.Headers.SetCookie.ToString();
        Assert.Contains("sso_token=new-cookie-access-jwe", setCookie, StringComparison.Ordinal);
        Assert.Contains("sso_refresh_token=secret-cookie-refresh-value", setCookie, StringComparison.Ordinal);

        var json = JsonSerializer.Serialize(response, WebJsonOptions);
        Assert.DoesNotContain("secret-cookie-refresh-value", json, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        var body = doc.RootElement.GetProperty("body");
        Assert.False(body.TryGetProperty("refreshToken", out _));
        Assert.Equal(30, body.GetProperty("expiresInMinutes").GetInt32());
        Assert.Equal(450, body.GetProperty("refreshExpiresInMinutes").GetInt32());
    }

    /// <summary>
    /// TC-19：跨站來源（Origin: https://evil.example）以 Cookie 呼叫 POST /api/auth/refresh，應回傳 403 + 99-004 且不呼叫 RefreshTokenAsync。
    /// </summary>
    [Fact]
    public async Task TC19_Refresh_CookieModeCrossSiteOrigin_Returns403WithoutConsumingRefreshToken()
    {
        var tokenService = new FakeTokenService();
        var controller = CreateController(tokenService);
        controller.Request.Scheme = "https";
        controller.Request.IsHttps = true;
        controller.Request.Host = new HostString("test3.gd.com");
        controller.Request.Headers.Origin = "https://evil.example";
        controller.Request.Headers.Cookie = "sso_refresh_token=victim-refresh-cookie";

        var response = await controller.Refresh(request: null);

        Assert.Equal(StatusCodes.Status403Forbidden, controller.Response.StatusCode);
        Assert.Equal(GDExCode.Forbidden.Code, response.Header.Code);
        Assert.Equal(0, tokenService.RefreshCallCount);
    }

    /// <summary>
    /// TC-20：GET /api/auth/Me 遇過期 JWE 或缺少 sso_token 但有 sso_refresh_token Cookie 時，皆回傳 HTTP 401 + SSO-003。
    /// </summary>
    [Fact]
    public async Task TC20_Me_WhenTokenExpiredOrMissingAccessWithRefreshCookie_Returns401WithSso003()
    {
        // 情境 1：帶過期 Access Token（ValidateTokenAsync 拋出 TokenExpired）
        var expiredTokenService = new FakeTokenService
        {
            ValidateHandler = _ => throw new GDException(SsoProxyCode.TokenExpired)
        };
        var controller1 = CreateController(expiredTokenService);
        controller1.Request.Headers.Authorization = "Bearer expired.jwe.token.value.tag";

        var resp1 = await controller1.Me();
        Assert.Equal(StatusCodes.Status401Unauthorized, controller1.Response.StatusCode);
        Assert.Equal(SsoProxyCode.TokenExpired.Code, resp1.Header.Code);

        // 情境 2：瀏覽器已清除過期 sso_token，僅留 sso_refresh_token Cookie
        var controller2 = CreateController(new FakeTokenService());
        controller2.Request.Headers.Cookie = "sso_refresh_token=remaining-refresh-cookie";

        var resp2 = await controller2.Me();
        Assert.Equal(StatusCodes.Status401Unauthorized, controller2.Response.StatusCode);
        Assert.Equal(SsoProxyCode.TokenExpired.Code, resp2.Header.Code);
    }

    /// <summary>
    /// 驗證 PathValidatorService 綠色通道包含 /api/auth/token 與 /api/auth/refresh，避免換發端點遭 Middleware 攔截。
    /// </summary>
    [Theory]
    [InlineData("/api/auth")]
    [InlineData("/api/auth/token")]
    [InlineData("/api/auth/refresh")]
    public void PathValidatorService_AllowsAuthTokenAndRefreshEndpoints(string path)
    {
        var validator = new PathValidatorService(new ConfigurationBuilder().Build());
        Assert.True(validator.IsBypassable(path));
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

    private sealed class StubLoginService : ILoginService
    {
        public Task<LoginResult> AuthenticateAsync(string idno, string password)
            => Task.FromResult(new LoginResult
            {
                Success = true,
                Token = "mock-access-token",
                Idno = idno,
                ExpiresInMinutes = 30,
                RefreshToken = "mock-refresh-token",
                RefreshExpiresInMinutes = 480,
                RefreshExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(480)
            });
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
