using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using gd.Core;
using gd.Util;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NLog;
using ssoproxymgr.Models;

namespace ssoproxymgr.Controllers;

public class AccountController : Controller
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;

    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public AccountController(IConfiguration configuration, IHttpClientFactory httpClientFactory)
    {
        _configuration = configuration;
        _httpClientFactory = httpClientFactory;
    }

    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> Login(string? returnUrl = null)
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.AccountController.Login(GET)");
        _logger.Trace(profiler.StartLog("params: returnUrl={ReturnUrl}"), returnUrl);

        try
        {
            var loginUser = HttpContext.Session.GetLoginUser();
            if (User.Identity?.IsAuthenticated == true && loginUser is not null && !string.IsNullOrWhiteSpace(loginUser.Username))
            {
                var redirectUrl = "/index";
                _logger.Info(profiler.StopLog("params: returnUrl={ReturnUrl}, result=LocalRedirect({RedirectUrl})"), returnUrl, redirectUrl);
                return LocalRedirect(redirectUrl);
            }

            if (User.Identity?.IsAuthenticated == true && loginUser is null)
            {
                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }

            ViewData["ReturnUrl"] = returnUrl;
            _logger.Info(profiler.StopLog("params: returnUrl={ReturnUrl}, result=View(Login)"), returnUrl);
            return View();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: returnUrl={ReturnUrl}, error={Error}"), returnUrl, ex.Message);
            throw;
        }
    }

    [AllowAnonymous]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(string username, string password, string? returnUrl = null)
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.AccountController.Login(POST)");
        _logger.Trace(profiler.StartLog("params: username={Username}, password={Password}, returnUrl={ReturnUrl}"), username, password, returnUrl);
        var maskedPassword = string.IsNullOrEmpty(password) ? "(empty)" : "***";
        _logger.Trace(profiler.StartLog("params: username={Username}, password={Password}, returnUrl={ReturnUrl}"), username, maskedPassword, returnUrl);

        try
        {
            var expectedUsername = _configuration["ManagerAuth:Username"];
            var expectedPassword = _configuration["ManagerAuth:Password"];
            var environment = _configuration["environment"];

            if (string.Equals(username, expectedUsername, StringComparison.Ordinal) &&
                string.Equals(password, expectedPassword, StringComparison.Ordinal))
            {
                string proxyToken = string.Empty;
                // In dev environment, no need to get proxy token.
                if (environment != "development" && string.IsNullOrWhiteSpace(proxyToken))
                {
                    proxyToken = await GetSsoProxyTokenAsync() ?? string.Empty;
                    _logger.Debug("ssoproxy token retrieved: hasToken={HasToken}", !string.IsNullOrWhiteSpace(proxyToken));
                    if (Util.IsEmpty(proxyToken))
                    {
                        ViewData["ReturnUrl"] = returnUrl;
                        ViewBag.ErrorMessage = "登入成功，但無法取得 ssoproxy API Token。";
                        _logger.Info(profiler.StopLog("params: username={Username}, password={Password}, returnUrl={ReturnUrl}, result=View(TokenError)"), username, maskedPassword, returnUrl);
                        return View();
                    }
                }

                var claims = new[]
                {
                    new Claim(ClaimTypes.Name, username),
                    new Claim("SsoproxyAccessToken", proxyToken)
                };

                var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
                var principal = new ClaimsPrincipal(identity);

                await HttpContext.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    principal,
                    new AuthenticationProperties
                    {
                        IsPersistent = true,
                        ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8)
                    });

                HttpContext.Session.SetLoginUser(new LoginUserSession
                {
                    Username = username,
                    SsoproxyAccessToken = proxyToken,
                    LoginAtUtc = DateTimeOffset.UtcNow
                });

                var redirectUrl = string.IsNullOrWhiteSpace(returnUrl) || !Url.IsLocalUrl(returnUrl) || returnUrl == "/"
                    ? "/index"
                    : returnUrl;

                _logger.Info(profiler.StopLog("params: username={Username}, password={Password}, returnUrl={ReturnUrl}, result=LocalRedirect({RedirectUrl})"), username, maskedPassword, returnUrl, redirectUrl);
                return LocalRedirect(redirectUrl);
            }

            ViewData["ReturnUrl"] = returnUrl;
            ViewBag.ErrorMessage = "帳號或密碼錯誤。";
            _logger.Info(profiler.StopLog("params: username={Username}, password={Password}, returnUrl={ReturnUrl}, result=View(InvalidCredentials)"), username, maskedPassword, returnUrl);
            return View();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: username={Username}, password={Password}, returnUrl={ReturnUrl}, error={Error}"), username, maskedPassword, returnUrl, ex.Message);
            throw;
        }
    }

    [Authorize]
    [HttpGet]
    public async Task<IActionResult> Logout()
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.AccountController.Logout");
        var currentUser = User.Identity?.Name;
        _logger.Trace(profiler.StartLog("params: user={User}"), currentUser);

        try
        {
            HttpContext.Session.ClearLoginUser();
            HttpContext.Session.Clear();
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            _logger.Info(profiler.StopLog("params: user={User}, result=RedirectToAction(Login)"), currentUser);
            return RedirectToAction(nameof(Login));
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: user={User}, error={Error}"), currentUser, ex.Message);
            throw;
        }
    }

    private async Task<string?> GetSsoProxyTokenAsync()
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.AccountController.GetSsoProxyTokenAsync");
        _logger.Trace(profiler.StartLog("params: (none)"));

        var ssoproxyApiBaseUrl = _configuration["SsoproxyApiBaseUrl"] ?? "http://localhost";
        var username = _configuration["ManagerAuth:Username"] ?? "admin";
        var password = _configuration["ManagerAuth:Password"] ?? "admin123";

        var endpoints = new[]
        {
            $"{ssoproxyApiBaseUrl.TrimEnd('/')}/api/Auth/token"
        };

        using var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);

        foreach (var endpoint in endpoints)
        {
            try
            {
                using var response = await client.PostAsJsonAsync(endpoint, new { Username = username, Password = password });
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                var payload = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(payload);

                string? resultToken = null;
                if (doc.RootElement.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object)
                {
                    if (body.TryGetProperty("Token", out var token) && token.ValueKind == JsonValueKind.String)
                    {
                        resultToken = token.GetString();
                    }
                    else if (body.TryGetProperty("token", out var lowerToken) && lowerToken.ValueKind == JsonValueKind.String)
                    {
                        resultToken = lowerToken.GetString();
                    }
                }
                else if (doc.RootElement.TryGetProperty("Token", out var rootToken) && rootToken.ValueKind == JsonValueKind.String)
                {
                    resultToken = rootToken.GetString();
                }
                else if (doc.RootElement.TryGetProperty("token", out var rootLowerToken) && rootLowerToken.ValueKind == JsonValueKind.String)
                {
                    resultToken = rootLowerToken.GetString();
                }

                if (resultToken is not null)
                {
                    _logger.Info(profiler.StopLog("params: (none), result=TokenRetrieved(length={Length})"), resultToken.Length);
                    return resultToken;
                }
            }
            catch (Exception ex)
            {
                _logger.Error(ex, profiler.StopLog("params: (none), endpoint={Endpoint}, error={Error}"), endpoint, ex.Message);
                throw new GDException(GDExCode.Timeout);
            }
        }

        _logger.Info(profiler.StopLog("params: (none), result=null"));
        return null;
    }
}
