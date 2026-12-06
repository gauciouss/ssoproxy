using System.Diagnostics;
using gd.Core;
using gd.Util;
using Microsoft.AspNetCore.Mvc;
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
    private readonly IWebHostEnvironment _environment;
    private readonly ICaptchaService _captchaService;

    public HomeController(
        ILoginService loginService,
        IConfiguration configuration,
        ITokenService tokenService,
        IWebHostEnvironment environment,
        ICaptchaService captchaService)
    {
        _loginService = loginService;
        _configuration = configuration;
        _tokenService = tokenService;
        _environment = environment;
        _captchaService = captchaService;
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
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> SsoLogin(string? returnUrl)
    {
        ViewData["ReturnUrl"] = NormalizeReturnUrl(returnUrl);

        try
        {
            var challenge = await _captchaService.GenerateAsync();
            ViewData["CaptchaId"] = challenge.CaptchaId;
            ViewData["CaptchaImageDataUrl"] = challenge.ImageDataUrl;
        }
        catch (GDException ex)
        {
            _logger.Warn(ex, "[SSO_CAPTCHA_UNAVAILABLE] Unable to generate CAPTCHA challenge for SsoLogin page.");
            ViewData["CaptchaErrorMessage"] = "驗證碼服務暫時無法使用，請稍後重試。";
        }

        return View();
    }

    [HttpGet("/Home/Captcha")]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> Captcha()
    {
        try
        {
            var challenge = await _captchaService.GenerateAsync();
            return Ok(new
            {
                captchaId = challenge.CaptchaId,
                imageDataUrl = challenge.ImageDataUrl,
                expiresInSeconds = challenge.ExpiresInSeconds
            });
        }
        catch (GDException ex)
        {
            _logger.Warn(ex, "[SSO_CAPTCHA_UNAVAILABLE] Unable to refresh CAPTCHA challenge.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "驗證碼服務暫時無法使用，請稍後再試。"
            });
        }
    }



    [HttpPost("/Login/SubmitSsoLogin")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SubmitSsoLogin(string username, string password, string? captchaId, string? captchaInput, string? returnUrl)
    {
        Profiler profiler = new Profiler();
        var safeReturnUrl = NormalizeReturnUrl(returnUrl);
        _logger.Trace(profiler.StartLog("Processing SSO login request. username={Username}, returnUrl={ReturnUrl}"), username, safeReturnUrl);
        // 1. 伺服器端一次性圖形驗證碼校驗
        bool isCaptchaValid;
        try
        {
            isCaptchaValid = await _captchaService.ValidateAsync(captchaId, captchaInput);
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("[SSO_LOGIN_CAPTCHA_UNAVAILABLE] CAPTCHA validation unavailable for user {Username}."), username);
            TempData["ErrorMessage"] = "驗證碼服務暫時無法使用，請稍後再試！";
            return RedirectToAction("SsoLogin", new { returnUrl = safeReturnUrl });
        }

        if (!isCaptchaValid)
        {
            TempData["ErrorMessage"] = "圖形驗證碼錯誤或已過期，請重新輸入！";
            _logger.Info(profiler.StopLog("[SSO_LOGIN_CAPTCHA_ERROR] CAPTCHA validation failed for user {Username}."), username);
            return RedirectToAction("SsoLogin", new { returnUrl = safeReturnUrl });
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
            return RedirectToAction("SsoLogin", new { returnUrl = safeReturnUrl });
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "[SSO_LOGIN_EXCEPTION] An error occurred during SSO login for user {Username}: {ErrorMessage}", username, ex.Message);
            TempData["ErrorMessage"] = "登入過程中發生錯誤，請稍後再試！";
            return RedirectToAction("SsoLogin", new { returnUrl = safeReturnUrl });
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
            _logger.Info(profiler.StopLog("[SSO_LOGIN_SUCCESS] User {Username} logged in successfully; target URL: {TargetUrl}"), username, safeReturnUrl);
            return Redirect(safeReturnUrl);
        }
        _logger.Warn(profiler.StopLog("[SSO_LOGIN_FAILURE] User {Username} login failed: {ErrorMessage}"), username, result.ErrorMessage);
        TempData["ErrorMessage"] = result.ErrorMessage ?? "帳號或密碼錯誤！";
        return RedirectToAction("SsoLogin", new { returnUrl = safeReturnUrl });
    }

    internal string NormalizeReturnUrl(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            return "/";
        }

        var candidate = returnUrl.Trim();
        if (candidate.Any(char.IsControl) || candidate.Contains('\\'))
        {
            return "/";
        }

        if (!candidate.StartsWith('/'))
        {
            return "/";
        }

        if (candidate.Length > 1 && (candidate[1] == '/' || candidate[1] == '\\'))
        {
            return "/";
        }

        if (Url is not null && !Url.IsLocalUrl(candidate))
        {
            return "/";
        }

        return candidate;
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
    [ValidateAntiForgeryToken]
    public void Logout(string? returnUrl)
    {
        var ssoToken = Request.Cookies["sso_token"];
        if (!Util.IsEmpty(ssoToken))
        {
            _logger.Info("[SSO_LOGOUT] Logging out user.");
            // 1. 從 Redis 中移除 Token
            _tokenService.RemoveTokenAsync(ssoToken!).GetAwaiter().GetResult();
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
        Response.Redirect(targetUrl);
    }

}
