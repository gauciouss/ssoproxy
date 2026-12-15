using System.Text.Json;
using gd.Core;
using gd.Util;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using NLog;
using ssoproxy.Core;
using ssoproxy.Models;
using ssoproxy.Services.Auth;

namespace ssoproxy.Controllers;

/// <summary>
/// 提供使用者登入簽發雙憑證、顯式刷新、登出及查詢目前已驗證身分資訊之 API。
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    private readonly ITokenService _tokenService;
    private readonly ILoginService _loginService;
    private readonly IConfiguration? _configuration;
    private readonly IWebHostEnvironment? _environment;

    public AuthController(
        ITokenService tokenService,
        ILoginService loginService,
        IConfiguration? configuration = null,
        IWebHostEnvironment? environment = null)
    {
        _tokenService = tokenService;
        _loginService = loginService;
        _configuration = configuration;
        _environment = environment;
    }

    /// <summary>
    /// 使用者登入，驗證帳號密碼並產生 Access Token 與 Refresh Token 雙憑證。
    /// </summary>
    [HttpPost]
    [HttpPost("token")]
    public async Task<ResponseEntity> CreateToken([FromBody] TokenRequest? request)
    {
        var profiler = new Profiler(nameof(AuthController));
        var inputParams = new { Method = nameof(CreateToken), Username = request?.Username ?? "unknown", Password = "[REDACTED]" };
        _logger.Trace(profiler.StartLog("Issuing token pair. Input: {@Input}"), inputParams);

        try
        {
            SsoCookieHelper.ApplyNoStoreHeaders(Response);

            if (request is null)
            {
                profiler.Stop();
                var invalidResponse = new ResponseEntity(
                    body: null,
                    code: GDExCode.InvalidInput,
                    execTime: profiler.ExecutionTime);
                _logger.Warn(profiler.StopLog("Empty CreateToken request. Input: {@Input}, Output: {@Output}"), inputParams, invalidResponse);
                return invalidResponse;
            }

            var loginResult = await _loginService.AuthenticateAsync(request.Username, request.Password);
            profiler.Stop();

            var response = new ResponseEntity(
                body: new
                {
                    Token = loginResult.Token,
                    ExpiresInMinutes = loginResult.ExpiresInMinutes,
                    RefreshToken = loginResult.RefreshToken,
                    RefreshExpiresInMinutes = loginResult.RefreshExpiresInMinutes,
                    RefreshExpiresAtUtc = loginResult.RefreshExpiresAtUtc
                },
                code: GDExCode.Success,
                execTime: profiler.ExecutionTime);

            _logger.Info(profiler.StopLog("[SSO_API_TOKEN_SUCCESS] Issued token pair. Input: {@Input}, Output: {@Output}"), inputParams, response);
            return response;
        }
        catch (GDException ex)
        {
            profiler.Stop();
            _logger.Error(ex, profiler.StopLog("[SSO_API_TOKEN_ERROR] Failed to issue token pair. Input: {@Input}"), inputParams);
            return new ResponseEntity(
                body: null,
                code: ex.ErrorCode ?? ex.ExceptionCode?.Code ?? GDExCode.UnknownError.Code,
                message: ex.Message,
                execTime: profiler.ExecutionTime);
        }
    }

    /// <summary>
    /// 顯式刷新雙憑證 API（支援 Bearer JSON Body 模式與同源 Cookie 模式）。
    /// </summary>
    [HttpPost("refresh")]
    public async Task<ResponseEntity> Refresh(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshTokenRequest? request = null)
    {
        var profiler = new Profiler(nameof(AuthController));
        var hasBodyRefreshToken = !Util.IsEmpty(request?.RefreshToken);
        var isCookieMode = !hasBodyRefreshToken;
        var inputParams = new { Method = nameof(Refresh), Mode = isCookieMode ? "Cookie" : "Bearer" };
        _logger.Trace(profiler.StartLog("Processing refresh token request. Input: {@Input}"), inputParams);

        try
        {
            SsoCookieHelper.ApplyNoStoreHeaders(Response);

            string refreshTokenToUse;
            if (isCookieMode)
            {
                var hasCookieRefreshToken = SsoCookieHelper.TryGetSsoRefreshTokenCookie(Request, out var cookieRefreshToken);
                if (!hasCookieRefreshToken)
                {
                    profiler.Stop();
                    Response.StatusCode = StatusCodes.Status400BadRequest;
                    var missingResponse = new ResponseEntity(
                        body: null,
                        code: GDExCode.InvalidInput,
                        execTime: profiler.ExecutionTime);
                    _logger.Warn(profiler.StopLog("[SSO_REFRESH_FAIL] Missing refresh token in body and cookie. Input: {@Input}, Output: {@Output}"), inputParams, missingResponse);
                    return missingResponse;
                }

                // BR-10：Cookie 模式強制執行同源 CSRF 驗證，失敗時不消耗既有 Refresh Token
                if (!CookieCsrfValidator.IsSameOriginRequest(Request, _configuration))
                {
                    profiler.Stop();
                    Response.StatusCode = StatusCodes.Status403Forbidden;
                    var csrfResponse = new ResponseEntity(
                        body: null,
                        code: GDExCode.Forbidden,
                        execTime: profiler.ExecutionTime);
                    _logger.Warn(
                        profiler.StopLog("[SSO_CSRF_BLOCKED] Rejected cross-site cookie refresh request. Host={Host}, Input: {@Input}"),
                        Request.Host.Value,
                        inputParams);
                    return csrfResponse;
                }

                refreshTokenToUse = cookieRefreshToken!;
            }
            else
            {
                refreshTokenToUse = request!.RefreshToken!.Trim();
            }

            var tokenPair = await _tokenService.RefreshTokenAsync(refreshTokenToUse);
            profiler.Stop();

            if (isCookieMode)
            {
                SsoCookieHelper.AppendAuthCookieWithExpiry(
                    Response,
                    Request,
                    _configuration,
                    _environment,
                    tokenPair.AccessToken,
                    tokenPair.AccessExpiresAtUtc);

                SsoCookieHelper.AppendRefreshCookie(
                    Response,
                    Request,
                    _configuration,
                    _environment,
                    tokenPair.RefreshToken,
                    tokenPair.RefreshExpiresAtUtc);

                // BR-10：Cookie 模式回應 Body 僅回傳有效期限資訊，不暴露明文 refreshToken
                var cookieResponse = new ResponseEntity(
                    body: new
                    {
                        ExpiresInMinutes = tokenPair.AccessExpiresInMinutes,
                        AccessExpiresAtUtc = tokenPair.AccessExpiresAtUtc,
                        RefreshExpiresInMinutes = tokenPair.RefreshExpiresInMinutes,
                        RefreshExpiresAtUtc = tokenPair.RefreshExpiresAtUtc
                    },
                    code: GDExCode.Success,
                    execTime: profiler.ExecutionTime);

                _logger.Info(profiler.StopLog("[SSO_REFRESH_SUCCESS] Refreshed session in cookie mode. Input: {@Input}, Output: {@Output}"), inputParams, cookieResponse);
                return cookieResponse;
            }

            var bearerResponse = new ResponseEntity(
                body: new
                {
                    Token = tokenPair.AccessToken,
                    ExpiresInMinutes = tokenPair.AccessExpiresInMinutes,
                    AccessExpiresAtUtc = tokenPair.AccessExpiresAtUtc,
                    RefreshToken = tokenPair.RefreshToken,
                    RefreshExpiresInMinutes = tokenPair.RefreshExpiresInMinutes,
                    RefreshExpiresAtUtc = tokenPair.RefreshExpiresAtUtc
                },
                code: GDExCode.Success,
                execTime: profiler.ExecutionTime);

            _logger.Info(profiler.StopLog("[SSO_REFRESH_SUCCESS] Refreshed session in bearer mode. Input: {@Input}, Output: {@Output}"), inputParams, bearerResponse);
            return bearerResponse;
        }
        catch (GDException ex)
        {
            profiler.Stop();
            if (isCookieMode)
            {
                SsoCookieHelper.DeleteAllAuthCookies(Response, Request, _configuration, _environment);
            }

            var errorCode = ex.ErrorCode ?? ex.ExceptionCode?.Code ?? GDExCode.UnknownError.Code;
            Response.StatusCode = string.Equals(errorCode, SsoProxyCode.RedisConnectionError.Code, StringComparison.Ordinal)
                ? StatusCodes.Status500InternalServerError
                : StatusCodes.Status401Unauthorized;

            _logger.Warn(ex, profiler.StopLog("[SSO_REFRESH_FAIL] Refresh request failed. Input: {@Input}, ErrorCode={ErrorCode}"), inputParams, errorCode);
            return new ResponseEntity(
                body: null,
                code: errorCode,
                message: ex.Message,
                execTime: profiler.ExecutionTime);
        }
    }

    /// <summary>
    /// 登出使用者，立即撤銷所屬登入鏈（familyId）之 Access Token 與 Refresh Token，並清除雙 Cookie。
    /// </summary>
    [HttpPost("logout")]
    public async Task<ResponseEntity> Logout()
    {
        var profiler = new Profiler(nameof(AuthController));

        try
        {
            var authHeader = Request.Headers.Authorization.FirstOrDefault();
            var hasAuthHeader = !Util.IsEmpty(authHeader);
            var hasCookieToken = SsoCookieHelper.TryGetSsoTokenCookie(Request, out var cookieToken);
            var hasRefreshCookie = SsoCookieHelper.TryGetSsoRefreshTokenCookie(Request, out var refreshCookieToken);
            var isCookieAuthenticated = !hasAuthHeader && (hasCookieToken || hasRefreshCookie);

            if (isCookieAuthenticated)
            {
                if (!CookieCsrfValidator.IsSameOriginRequest(Request, _configuration))
                {
                    profiler.Stop();
                    _logger.Warn(profiler.StopLog("[SSO_CSRF_BLOCKED] Rejected cross-site cookie logout request. Host={Host}"), Request.Host.Value);
                    Response.StatusCode = StatusCodes.Status403Forbidden;
                    return new ResponseEntity(
                        body: null,
                        code: GDExCode.Forbidden,
                        execTime: profiler.ExecutionTime);
                }

                if (hasCookieToken)
                {
                    authHeader = $"Bearer {cookieToken}";
                }
            }

            var inputParams = new { Method = nameof(Logout), AuthHeader = authHeader, HasRefreshCookie = hasRefreshCookie };
            _logger.Info(profiler.StartLog("Logging out user. Input: {@Input}"), inputParams);

            if (Util.IsEmpty(authHeader) && !hasRefreshCookie)
            {
                profiler.Stop();
                Response.StatusCode = StatusCodes.Status401Unauthorized;
                var unauthorizedResponse = new ResponseEntity(
                    body: null,
                    code: GDExCode.Unauthorized,
                    execTime: profiler.ExecutionTime);
                _logger.Info(profiler.StopLog("Logout request missing credentials. Input: {@Input}, Output: {@Output}"), inputParams, unauthorizedResponse);
                return unauthorizedResponse;
            }

            if (!Util.IsEmpty(authHeader))
            {
                var token = authHeader!.Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase).Trim();
                await _tokenService.RevokeSessionByAccessTokenAsync(token);
            }

            if (hasRefreshCookie && !Util.IsEmpty(refreshCookieToken))
            {
                await _tokenService.RevokeSessionByRefreshTokenAsync(refreshCookieToken!);
            }

            SsoCookieHelper.DeleteAllAuthCookies(Response, Request, _configuration, _environment);

            profiler.Stop();
            var response = new ResponseEntity(
                body: null,
                code: GDExCode.Success,
                execTime: profiler.ExecutionTime);
            _logger.Info(profiler.StopLog("User logged out successfully. Input: {@Input}, Output: {@Output}"), inputParams, response);
            return response;
        }
        catch (GDException ex)
        {
            profiler.Stop();
            _logger.Error(ex, profiler.StopLog("Logout failed: {Message}"), ex.Message);
            return new ResponseEntity(
                body: null,
                code: ex.ErrorCode ?? ex.ExceptionCode?.Code ?? GDExCode.UnknownError.Code,
                message: ex.Message,
                execTime: profiler.ExecutionTime);
        }
    }

    /// <summary>
    /// 取得目前 Token 對應的使用者資訊；過期或無效時回傳 HTTP 401 與對應錯誤碼（SSO-003 / SSO-001）。
    /// </summary>
    [HttpGet("Me")]
    public async Task<ResponseEntity> Me()
    {
        var profiler = new Profiler(nameof(AuthController));
        var authHeader = Request.Headers.Authorization.FirstOrDefault();
        var hasAuthHeader = !Util.IsEmpty(authHeader);
        string? cookieToken = null;
        var hasCookieToken = !hasAuthHeader && SsoCookieHelper.TryGetSsoTokenCookie(Request, out cookieToken);
        var hasRefreshCookie = !hasAuthHeader && SsoCookieHelper.TryGetSsoRefreshTokenCookie(Request, out _);

        if (hasCookieToken)
        {
            authHeader = $"Bearer {cookieToken}";
        }

        var inputParams = new { Method = nameof(Me), HasAuthHeader = !Util.IsEmpty(authHeader), HasRefreshCookie = hasRefreshCookie };
        _logger.Trace(profiler.StartLog("Retrieving authenticated user info. Input: {@Input}"), inputParams);

        if (Util.IsEmpty(authHeader))
        {
            profiler.Stop();
            Response.StatusCode = StatusCodes.Status401Unauthorized;

            if (hasRefreshCookie)
            {
                // API-03 / BR-03：缺少 sso_token 但有 sso_refresh_token Cookie，回傳 401 + SSO-003
                var expiredResponse = new ResponseEntity(
                    body: null,
                    code: SsoProxyCode.TokenExpired,
                    execTime: profiler.ExecutionTime);
                _logger.Info(profiler.StopLog("[SSO_TOKEN_EXPIRED] Missing sso_token with refresh cookie on /api/auth/Me. Input: {@Input}, Output: {@Output}"), inputParams, expiredResponse);
                return expiredResponse;
            }

            var missingResponse = new ResponseEntity(
                body: null,
                code: GDExCode.Unauthorized,
                execTime: profiler.ExecutionTime);
            _logger.Info(profiler.StopLog("[SSO_MISSING_TOKEN] Missing credentials on /api/auth/Me. Input: {@Input}, Output: {@Output}"), inputParams, missingResponse);
            return missingResponse;
        }

        string? userInfoJson;
        try
        {
            userInfoJson = await _tokenService.ValidateTokenAsync(authHeader);
        }
        catch (GDException ex)
        {
            profiler.Stop();
            var errorCode = ex.ErrorCode ?? ex.ExceptionCode?.Code ?? GDExCode.UnknownError.Code;
            Response.StatusCode = string.Equals(errorCode, SsoProxyCode.RedisConnectionError.Code, StringComparison.Ordinal)
                ? StatusCodes.Status500InternalServerError
                : StatusCodes.Status401Unauthorized;

            _logger.Warn(ex, profiler.StopLog("Token validation failed on /api/auth/Me. Input: {@Input}, ErrorCode={ErrorCode}"), inputParams, errorCode);
            return new ResponseEntity(
                body: null,
                code: errorCode,
                message: ex.Message,
                execTime: profiler.ExecutionTime);
        }

        if (Util.IsEmpty(userInfoJson))
        {
            profiler.Stop();
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            var emptyResponse = new ResponseEntity(
                body: null,
                code: GDExCode.Unauthorized,
                execTime: profiler.ExecutionTime);
            _logger.Info(profiler.StopLog("Empty user info returned on /api/auth/Me. Input: {@Input}, Output: {@Output}"), inputParams, emptyResponse);
            return emptyResponse;
        }

        try
        {
            using var document = JsonDocument.Parse(userInfoJson!);
            var userInfo = document.RootElement.Clone();

            profiler.Stop();
            var response = new ResponseEntity(
                body: userInfo,
                code: GDExCode.Success,
                execTime: profiler.ExecutionTime);

            _logger.Info(profiler.StopLog("Retrieved authenticated user information successfully. Input: {@Input}, Output: {@Output}"), inputParams, response);
            return response;
        }
        catch (JsonException ex)
        {
            profiler.Stop();
            _logger.Error(ex, profiler.StopLog("Failed to parse authenticated user information. Input: {@Input}, UserInfoJson: {UserInfoJson}"), inputParams, userInfoJson);
            return new ResponseEntity(
                body: null,
                code: GDExCode.UnexpectedDataFormat,
                execTime: profiler.ExecutionTime);
        }
    }
}
