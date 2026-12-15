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
    public IActionResult SsoLogin(string? returnUrl)
    {
        ViewData["ReturnUrl"] = NormalizeReturnUrl(returnUrl);

        var publicGeneratePath = _configuration["CaptchaService:PublicGeneratePath"];
        var appId = _configuration["CaptchaService:AppId"];
        var scene = _configuration["CaptchaService:Scene"];

        ViewData["CaptchaEndpoint"] = StringUtil.IsNullOrWhiteSpace(publicGeneratePath)
            ? "/captcha/api/v1/challenges"
            : publicGeneratePath!.Trim();
        ViewData["CaptchaAppId"] = StringUtil.IsNullOrWhiteSpace(appId)
            ? "ssoproxy"
            : appId!.Trim();
        ViewData["CaptchaScene"] = StringUtil.IsNullOrWhiteSpace(scene)
            ? "login"
            : scene!.Trim();

        return View();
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
            SsoCookieHelper.ApplyNoStoreHeaders(Response);
            SsoCookieHelper.AppendAuthCookie(
                Response,
                Request,
                _configuration,
                _environment,
                result.Token!,
                result.ExpiresInMinutes);

            if (!Util.IsEmpty(result.RefreshToken))
            {
                var refreshExpiresAtUtc = result.RefreshExpiresAtUtc
                    ?? DateTimeOffset.UtcNow.AddMinutes(Math.Max(1, result.RefreshExpiresInMinutes));
                SsoCookieHelper.AppendRefreshCookie(
                    Response,
                    Request,
                    _configuration,
                    _environment,
                    result.RefreshToken!,
                    refreshExpiresAtUtc);
            }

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

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }

    /// <summary>
    /// 登出使用者，撤銷所屬登入鏈（含 Refresh Token）並清除雙 Cookie。
    /// </summary>
    [HttpPost("Logout")]
    [ValidateAntiForgeryToken]
    public async Task Logout(string? returnUrl)
    {
        var profiler = new Profiler(nameof(HomeController));
        var targetUrl = NormalizeReturnUrl(returnUrl);
        var inputParams = new { Method = nameof(Logout), ReturnUrl = targetUrl };
        _logger.Trace(profiler.StartLog("[SSO_LOGOUT] Processing browser logout. Input: {@Input}"), inputParams);

        var hasSsoToken = SsoCookieHelper.TryGetSsoTokenCookie(Request, out var ssoToken);
        var hasRefreshToken = SsoCookieHelper.TryGetSsoRefreshTokenCookie(Request, out var refreshToken);

        if (hasSsoToken || hasRefreshToken)
        {
            _logger.Info("[SSO_LOGOUT] Logging out user and revoking session family.");
            if (hasSsoToken && !Util.IsEmpty(ssoToken))
            {
                await _tokenService.RevokeSessionByAccessTokenAsync(ssoToken!);
            }

            if (hasRefreshToken && !Util.IsEmpty(refreshToken))
            {
                await _tokenService.RevokeSessionByRefreshTokenAsync(refreshToken!);
            }

            SsoCookieHelper.DeleteAllAuthCookies(Response, Request, _configuration, _environment);
        }

        _logger.Info(profiler.StopLog("[SSO_LOGOUT] User logged out successfully; redirecting to: {TargetUrl}. Input: {@Input}"), targetUrl, inputParams);
        Response.Redirect(targetUrl);
    }

}
