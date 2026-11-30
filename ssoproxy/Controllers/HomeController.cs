using System.Diagnostics;
using gd.Core;
using gd.Util;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NLog;
using ssoproxy.Models;
using ssoproxy.Services.Auth;

namespace ssoproxy.Controllers;

public class HomeController : Controller
{
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private readonly ILoginService _loginService;
    private readonly IConfiguration _configuration;
    private readonly ITokenService _tokenService;
    private readonly ICaptchaService _captchaService;
    private readonly IWebHostEnvironment _environment;

    public HomeController(
        ILoginService loginService,
        IConfiguration configuration,
        ITokenService tokenService,
        ICaptchaService captchaService,
        IWebHostEnvironment environment)
    {
        _loginService = loginService;
        _configuration = configuration;
        _tokenService = tokenService;
        _captchaService = captchaService;
        _environment = environment;
    }

    public IActionResult Index()
    {
        return View();
    }

    public IActionResult Privacy()
    {
        return View();
    }



    [HttpGet("/Home/SsoLogin")]
    public async Task<IActionResult> SsoLogin(string? returnUrl, CancellationToken ct)
    {
        var challenge = await _captchaService.GenerateCaptchaAsync(ct);
        ViewData["ReturnUrl"] = NormalizeReturnUrl(returnUrl);
        ViewData["CaptchaId"] = challenge.CaptchaId;
        ViewData["CaptchaImage"] = challenge.ImageDataUri;
        return View();
    }

    [HttpGet("/Home/Captcha")]
    [EnableRateLimiting("login")]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> GetCaptcha(CancellationToken ct)
    {
        var challenge = await _captchaService.GenerateCaptchaAsync(ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(new
        {
            captchaId = challenge.CaptchaId,
            imageDataUri = challenge.ImageDataUri
        });
    }

    [HttpPost("/Login/SubmitSsoLogin")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> SubmitSsoLogin(
        string username,
        string password,
        string captchaId,
        string captchaInput,
        string? returnUrl,
        CancellationToken ct)
    {
        var profiler = new Profiler(nameof(HomeController));
        _logger.Trace(profiler.StartLog("Processing SSO login request. username={Username}, returnUrl={ReturnUrl}"), username, returnUrl);

        // 1. 伺服器端一次性圖形驗證碼校驗（驗證後立即銷毀 Redis 紀錄）
        var isCaptchaValid = await _captchaService.ValidateAndConsumeAsync(captchaId, captchaInput, ct);
        if (!isCaptchaValid)
        {
            TempData["ErrorMessage"] = "圖形驗證碼比對錯誤或已過期，請重新輸入！";
            _logger.Info(profiler.StopLog("[SSO_LOGIN_CAPTCHA_ERROR] CAPTCHA validation failed for user {Username}."), username);
            return RedirectToAction("SsoLogin", new { returnUrl });
        }

        // 2. 使用 LoginService 進行帳號密碼驗證與 token 產生
        LoginResult result;
        try
        {
            result = await _loginService.AuthenticateAsync(username, password);
        }
        catch (GDException gdEx)
        {
            _logger.Warn(profiler.StopLog("[SSO_LOGIN_FAILURE] User {Username} login failed: {ErrorMessage}"), username, gdEx.Message);
            TempData["ErrorMessage"] = gdEx.Message;
            return RedirectToAction("SsoLogin", new { returnUrl });
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "[SSO_LOGIN_EXCEPTION] An error occurred during SSO login for user {Username}: {ErrorMessage}", username, ex.Message);
            TempData["ErrorMessage"] = "登入過程中發生錯誤，請稍後再試！";
            return RedirectToAction("SsoLogin", new { returnUrl });
        }

        if (result.Success)
        {
            Response.Cookies.Append("sso_token", result.Token!, new CookieOptions
            {
                HttpOnly = true,
                Secure = ShouldUseSecureCookie(),
                SameSite = SameSiteMode.Lax,
                Expires = DateTimeOffset.UtcNow.AddMinutes(result.ExpiresInMinutes),
                Path = "/",
                Domain = GetCookieDomain()
            });
            var targetUrl = NormalizeReturnUrl(returnUrl);
            _logger.Info(profiler.StopLog("[SSO_LOGIN_SUCCESS] User {Username} logged in successfully; target URL: {TargetUrl}"), username, targetUrl);
            return Redirect(targetUrl);
        }
        _logger.Warn(profiler.StopLog("[SSO_LOGIN_FAILURE] User {Username} login failed: {ErrorMessage}"), username, result.ErrorMessage);
        TempData["ErrorMessage"] = result.ErrorMessage ?? "帳號或密碼錯誤！";
        return RedirectToAction("SsoLogin", new { returnUrl });
    }

    private static string NormalizeReturnUrl(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            return "/";
        }

        if (returnUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            returnUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return "/";
        }

        if (!returnUrl.StartsWith("/", StringComparison.Ordinal))
        {
            return $"/{returnUrl}";
        }

        return returnUrl;
    }

    private string? GetCookieDomain()
    {
        var configuredDomain = _configuration["SsoCookieDomain"]?.Trim();
        if (string.IsNullOrWhiteSpace(configuredDomain))
        {
            return null;
        }

        var domain = configuredDomain.TrimStart('.');
        var host = Request.Host.Host;
        return host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith($".{domain}", StringComparison.OrdinalIgnoreCase)
            ? configuredDomain
            : null;
    }

    private bool ShouldUseSecureCookie()
    {
        var configured = _configuration.GetValue<bool?>("Security:RequireSecureCookie");
        if (configured.HasValue)
        {
            return configured.Value;
        }

        return Request.IsHttps || !_environment.IsDevelopment();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }

    /// <summary>
    /// 登出使用者，移除對應的 Token 並清除 Cookie。
    /// </summary>
    /// <param name="returnUrl"></param>
    [HttpPost("Logout")]
    public async Task<IActionResult> Logout(string? returnUrl)
    {
        var ssoToken = Request.Cookies["sso_token"];
        if (!Util.IsEmpty(ssoToken))
        {
            _logger.Info("[SSO_LOGOUT] Logging out user.");
            // 1. 從 Redis 中移除 Token
            await _tokenService.RemoveTokenAsync(ssoToken!);
            // 2. 從 Cookie 中刪除 Token
            Response.Cookies.Delete("sso_token", new CookieOptions
            {
                HttpOnly = true,
                Secure = ShouldUseSecureCookie(),
                SameSite = SameSiteMode.Lax,
                Path = "/",
                Domain = GetCookieDomain()
            });
        }

        var targetUrl = NormalizeReturnUrl(returnUrl);
        _logger.Info("[SSO_LOGOUT] User logged out successfully; redirecting to: {TargetUrl}", targetUrl);
        return Redirect(targetUrl);
    }

}
