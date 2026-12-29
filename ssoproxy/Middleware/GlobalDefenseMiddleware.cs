using gd.Core;
using gd.Util;
using NLog;
using ssoproxy.Core;
using ssoproxy.Filters;
using ssoproxy.Repository.Redis;
using ssoproxy.Services.Auth;

namespace ssoproxy.Middleware;

/// <summary>
/// 全局防禦中介軟體，負責執行綠色通道放行、請求分流（API/AJAX 回傳 401 + SSO-003；瀏覽器整頁導覽執行 3B 現場無感續期）、
/// 下游憑證隔離（移除 Authorization 與 sso_refresh_token）以及 X-User-Info 注入。
/// </summary>
public class GlobalDefenseMiddleware
{
    private readonly RequestDelegate _next;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    private readonly IRedisDatabase _redisDatabase;
    private readonly ITokenService _tokenService;
    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment? _environment;

    public GlobalDefenseMiddleware(
        RequestDelegate next,
        IRedisDatabase redisDatabase,
        ITokenService tokenService,
        IConfiguration configuration,
        IWebHostEnvironment? environment = null)
    {
        _next = next;
        _redisDatabase = redisDatabase;
        _tokenService = tokenService;
        _configuration = configuration;
        _environment = environment;
    }

    /// <summary>
    /// 調用中介軟體邏輯：檢查免驗證路徑與 IP 白名單，並依請求類型執行 Token 驗證、401 通知或 3B 現場續期。
    /// </summary>
    public async Task InvokeAsync(HttpContext context)
    {
        var profiler = new Profiler(nameof(GlobalDefenseMiddleware));
        var traceId = context.TraceIdentifier;
        var requestPath = context.Request.Path.Value ?? string.Empty;
        _logger.Trace(profiler.StartLog("Processing request. TraceId: {0}, path: {1}"), traceId, requestPath);

        try
        {
            var pathValidator = context.RequestServices.GetRequiredService<IPathValidatorService>();

            if (pathValidator.IsBypassable(requestPath))
            {
                _logger.Info(profiler.StopLog("[SSO_BYPASS] TraceId: {0}, path: {1}"), traceId, requestPath);
                await _next(context);
                return;
            }

            // 取得 bypass ip，不用驗證 token（統一使用精確白名單比對，避免子字串誤判）
            var bypassIP = _configuration["BypassIP"];
            var clientIP = HttpUtil.GetClientIp(context);
            _logger.Debug("client ip: {0}", clientIP);
            if (BypassIpFilter.IsIpAllowed(clientIP, bypassIP))
            {
                _logger.Info("clientIP: {0} in ByPassIP: {1}", clientIP, bypassIP);
                await _next(context);
                return;
            }

            var routeAuthPolicyService = context.RequestServices.GetService<IRouteAuthPolicyService>();
            if (routeAuthPolicyService is not null)
            {
                var routeDecision = routeAuthPolicyService.Evaluate(context);
                if (!routeDecision.RequireAuthentication)
                {
                    // 安全防禦：免驗證放行前一律清除外部可能偽造的 X-User-Info，並剝離 Refresh Cookie（BR-09）
                    context.Request.Headers.Remove("X-User-Info");
                    SsoCookieHelper.StripRefreshCookiesFromRequestHeader(context.Request);

                    if (routeDecision.Reason == RouteBypassReason.RouteNoTokenRequired)
                    {
                        _logger.Info(
                            profiler.StopLog("[SSO_ROUTE_PUBLIC_BYPASS] TraceId: {0}, route: {1}, host: {2}, path: {3}"),
                            traceId,
                            routeDecision.RouteId,
                            context.Request.Host.Value,
                            requestPath);
                    }
                    else
                    {
                        _logger.Info(
                            profiler.StopLog("[SSO_ROUTE_PATTERN_BYPASS] TraceId: {0}, route: {1}, host: {2}, path: {3}, pattern: {4}"),
                            traceId,
                            routeDecision.RouteId,
                            context.Request.Host.Value,
                            requestPath,
                            routeDecision.MatchedPattern);
                    }

                    await _next(context);
                    return;
                }
            }

            var rawAuthorizationHeader = context.Request.Headers.Authorization.FirstOrDefault();
            var hasAuthorizationHeader = !Util.IsEmpty(rawAuthorizationHeader);
            var authHeader = rawAuthorizationHeader;
            var authenticatedFromCookie = false;
            string? activeCookieToken = null;
            
            // 檢查是否有 Authorization Header，若無則檢查是否有
            if (!hasAuthorizationHeader &&
                SsoCookieHelper.TryGetSsoTokenCookie(context.Request, out var cookieToken))
            {
                authenticatedFromCookie = true;
                activeCookieToken = cookieToken;
                authHeader = $"Bearer {cookieToken}";
            }

            string? refreshCookieToken = null;
            var hasRefreshCookie = !hasAuthorizationHeader &&
                                   SsoCookieHelper.TryGetSsoRefreshTokenCookie(context.Request, out refreshCookieToken);
            var isApiOrAjax = IsApiOrAjaxRequest(context.Request);

            _logger.Debug("authHeader: {0}, isApiOrAjax: {1}, hasRefreshCookie: {2}", authHeader, isApiOrAjax, hasRefreshCookie);

            if (Util.IsEmpty(authHeader))
            {
                if (hasRefreshCookie)
                {
                    // BR-03：缺少 sso_token 但帶有 sso_refresh_token
                    if (isApiOrAjax)
                    {
                        _logger.Info(
                            profiler.StopLog("[SSO_TOKEN_EXPIRED] TraceId: {0}, API/AJAX missing sso_token with refresh cookie; returning 401 SSO-003. path={1}"),
                            traceId,
                            requestPath);
                        // API/AJAX 回傳 401 + SSO-003
                        await WriteUnauthorizedJsonAsync(context, SsoProxyCode.TokenExpired, profiler);
                        return;
                    }

                    // 瀏覽器整頁導覽進入子模式 3B 現場無感續期
                    var refreshed = await TryInlineBrowserRefreshAsync(
                        context,
                        refreshCookieToken!,
                        profiler,
                        traceId,
                        requestPath);
                    if (refreshed)
                    {
                        await _next(context);
                        return;
                    }

                    SsoCookieHelper.DeleteAllAuthCookies(context.Response, context.Request, _configuration, _environment);
                    RedirectToLogin(context, profiler, traceId, "[SSO_AUTH_FAIL] 3B inline refresh failed");
                    return;
                }

                // 完全缺少 Access 與 Refresh 憑證
                if (isApiOrAjax)
                {
                    _logger.Info(
                        profiler.StopLog("[SSO_MISSING_TOKEN] TraceId: {0}, API/AJAX request missing token; returning 401 99-003. path={1}"),
                        traceId,
                        requestPath);
                    
                    await WriteUnauthorizedJsonAsync(context, GDExCode.Unauthorized, profiler);
                    return;
                }

                RedirectToLogin(context, profiler, traceId, "[SSO_MISSING_TOKEN] request has no authentication token");
                return;
            }

            var hasSharedCookieDomain = !Util.IsEmpty(SsoCookieHelper.GetCookieDomain(_configuration, context.Request));
            var hasDuplicateCookie = authenticatedFromCookie && SsoCookieHelper.HasDuplicateSsoTokenCookie(context.Request);

            string? userJson = null;
            string? validatedToken = activeCookieToken;
            GDException? tokenExpiredException = null;
            GDException? lastTokenException = null;

            var candidateHeaders = BuildCandidateAuthHeaders(authHeader!, activeCookieToken, hasDuplicateCookie, context.Request);
            foreach (var candidate in candidateHeaders)
            {
                try
                {
                    var result = await _tokenService.ValidateTokenAsync(candidate.AuthHeader);
                    if (!Util.IsEmpty(result))
                    {
                        userJson = result;
                        validatedToken = candidate.RawToken;
                        tokenExpiredException = null;
                        lastTokenException = null;
                        break;
                    }
                }
                catch (GDException ex) when (string.Equals(ex.ErrorCode, SsoProxyCode.TokenExpired.Code, StringComparison.Ordinal))
                {
                    // Token 已過期，記錄錯誤
                    tokenExpiredException = ex;
                    lastTokenException = ex;
                }
                catch (GDException ex) when (string.Equals(ex.ErrorCode, SsoProxyCode.InvalidToken.Code, StringComparison.Ordinal))
                {
                    // Token 無效，記錄錯誤
                    lastTokenException = ex;
                }
            }

            if (!Util.IsEmpty(userJson))
            {
                context.Request.Headers.Remove("Authorization");
                context.Request.Headers["X-User-Info"] = userJson;

                if (IsHeaderToCookieBridgeEnabled() &&
                    ShouldBridgeBearerToCookie(context.Request, hasAuthorizationHeader))
                {
                    var rawBearerToken = ExtractBearerToken(rawAuthorizationHeader);
                    if (!Util.IsEmpty(rawBearerToken))
                    {
                        var expiresAtUtc = _tokenService.TryGetTokenExpiryUtc(rawBearerToken, out var tokenExpiresAtUtc)
                            ? tokenExpiresAtUtc
                            : DateTimeOffset.UtcNow.AddMinutes(_configuration.GetValue<int?>("Jwe:TokenExpiryMinutes") ?? 30);

                        // 防止 WebView 殘留其他使用者的 Refresh Cookie 導致後續 3B 續期跨帳號污染
                        if (SsoCookieHelper.TryGetSsoRefreshTokenCookie(context.Request, out _))
                        {
                            SsoCookieHelper.DeleteRefreshCookie(context.Response, context.Request, _configuration, _environment);
                        }

                        SsoCookieHelper.AppendAuthCookieWithExpiry(
                            context.Response,
                            context.Request,
                            _configuration,
                            _environment,
                            rawBearerToken,
                            expiresAtUtc);
                        SsoCookieHelper.ApplyNoStoreHeaders(context.Response);

                        var activeAccessCookieName = SsoCookieHelper.GetCookieName(_configuration, context.Request, _environment);
                        SsoCookieHelper.RewriteSsoTokenAndStripRefreshCookiesInRequestHeader(
                            context.Request,
                            rawBearerToken,
                            activeAccessCookieName);

                        _logger.Info(
                            "[SSO_HEADER_TO_COOKIE_BRIDGE] TraceId: {0}, host: {1}, path: {2}, cookieName: {3}",
                            traceId,
                            context.Request.Host.Host,
                            requestPath,
                            activeAccessCookieName);
                    }
                    else
                    {
                        SsoCookieHelper.StripRefreshCookiesFromRequestHeader(context.Request);
                    }
                }
                else
                {
                    if (hasSharedCookieDomain && hasDuplicateCookie && !Util.IsEmpty(validatedToken))
                    {
                        // 偵測到同名 sso_token（歷史 Host-Only Cookie 殘留）：
                        // 1. 正規化轉發給下游（如 Nuxt SSR）的 Cookie Header，僅保留有效 Token
                        // 2. 下發刪除 Host-Only Cookie 指令，讓瀏覽器自動清除殘留（保留跨子網域 Cookie）
                        SsoCookieHelper.NormalizeDuplicateSsoTokenHeader(context.Request, validatedToken!);
                        SsoCookieHelper.DeleteHostOnlyAuthCookie(context.Response, context.Request, _configuration, _environment);
                        _logger.Info("[SSO_COOKIE_HEAL] TraceId: {0}, purged stale host-only sso_token and normalized Cookie header for host {1}", traceId, context.Request.Host.Host);
                    }

                    // BR-09：所有轉發下游之請求一律剝離 Refresh Token Cookie
                    SsoCookieHelper.StripRefreshCookiesFromRequestHeader(context.Request);
                }

                _logger.Info(profiler.StopLog("[SSO_AUTH_SUCCESS] TraceId: {0}, path: {1}"), traceId, requestPath);
                await _next(context);
                return;
            }

            if (hasSharedCookieDomain && hasDuplicateCookie)
            {
                SsoCookieHelper.DeleteHostOnlyAuthCookie(context.Response, context.Request, _configuration, _environment);
            }

            var isExpired = tokenExpiredException is not null;

            if (isApiOrAjax)
            {
                if (isExpired)
                {
                    _logger.Info(
                        profiler.StopLog("[SSO_TOKEN_EXPIRED] TraceId: {0}, API/AJAX access token expired; returning 401 SSO-003. path={1}"),
                        traceId,
                        requestPath);
                    await WriteUnauthorizedJsonAsync(context, SsoProxyCode.TokenExpired, profiler);
                }
                else
                {
                    _logger.Info(
                        profiler.StopLog("[SSO_AUTH_FAIL] TraceId: {0}, API/AJAX access token invalid; returning 401 SSO-001. path={1}"),
                        traceId,
                        requestPath);
                    await WriteUnauthorizedJsonAsync(context, SsoProxyCode.InvalidToken, profiler);
                }

                return;
            }

            // 瀏覽器整頁導覽（Cookie 模式）：若 Access Token 過期且存在 Refresh Cookie，執行子模式 3B 現場無感續期
            if (isExpired && authenticatedFromCookie && hasRefreshCookie)
            {
                var refreshed = await TryInlineBrowserRefreshAsync(
                    context,
                    refreshCookieToken!,
                    profiler,
                    traceId,
                    requestPath);
                if (refreshed)
                {
                    await _next(context);
                    return;
                }

                SsoCookieHelper.DeleteAllAuthCookies(context.Response, context.Request, _configuration, _environment);
                RedirectToLogin(context, profiler, traceId, "[SSO_AUTH_FAIL] 3B inline refresh failed");
                return;
            }

            var reason = lastTokenException is not null
                ? $"[SSO_AUTH_FAIL] token validation failed ({lastTokenException.Message})"
                : "[SSO_AUTH_FAIL] token expired or not found";
            RedirectToLogin(context, profiler, traceId, reason);
        }
        catch (Exception ex)
        {
            _logger.Error(profiler.StopLog("[SSO_GLOBAL_ERROR] TraceId: {0}, unexpected error occurred, exception: {1}"), traceId, ex.ToString());
            if (context.Response.HasStarted)
            {
                return;
            }

            if (requestPath.Equals("/Home/Error", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync($"系統發生內部錯誤，請提供 TraceId ({traceId}) 聯繫系統管理員。");
                return;
            }

            context.Response.Redirect("/Home/Error");
        }
    }

    /// <summary>
    /// 依 BR-02 / API-05 判斷請求是否屬於 API / AJAX 分支。
    /// </summary>
    internal static bool IsApiOrAjaxRequest(HttpRequest request)
    {
        if (!Util.IsEmpty(request.Headers.Authorization.FirstOrDefault()))
        {
            return true;
        }

        if (request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!HttpMethods.IsGet(request.Method))
        {
            return true;
        }

        if (!Util.IsEmpty(request.Headers["X-Requested-With"].FirstOrDefault()))
        {
            return true;
        }

        var secFetchMode = request.Headers["Sec-Fetch-Mode"].FirstOrDefault()?.Trim();
        if (string.Equals(secFetchMode, "cors", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(secFetchMode, "fetch", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var acceptHeader = request.Headers.Accept.ToString();
        if (Util.IsEmpty(acceptHeader) || !acceptHeader.Contains("text/html", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private bool IsHeaderToCookieBridgeEnabled()
    {
        return _configuration.GetValue<bool?>("Security:EnableHeaderToCookieBridge") ?? true;
    }

    /// <summary>
    /// 判斷是否應執行 UC-05 Header-to-Cookie 安全橋接（僅限明確攜帶 Bearer Header 之瀏覽器／WebView 整頁 GET 導覽）。
    /// </summary>
    internal static bool ShouldBridgeBearerToCookie(HttpRequest request, bool hasAuthorizationHeader)
    {
        if (!hasAuthorizationHeader)
        {
            return false;
        }

        if (!HttpMethods.IsGet(request.Method))
        {
            return false;
        }

        if (request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var xRequestedWith = request.Headers["X-Requested-With"].FirstOrDefault()?.Trim();
        if (string.Equals(xRequestedWith, "XMLHttpRequest", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var secFetchMode = request.Headers["Sec-Fetch-Mode"].FirstOrDefault()?.Trim();
        if (string.Equals(secFetchMode, "cors", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(secFetchMode, "fetch", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var acceptHeader = request.Headers.Accept.ToString();
        return !Util.IsEmpty(acceptHeader) &&
               acceptHeader.Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 由 Authorization 標頭萃取純 Token 字串（移除不分大小寫之 Bearer 前綴）。
    /// </summary>
    internal static string ExtractBearerToken(string? authHeader)
    {
        if (Util.IsEmpty(authHeader))
        {
            return string.Empty;
        }

        return authHeader!.Trim().Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase).Trim();
    }

    private async Task<bool> TryInlineBrowserRefreshAsync(
        HttpContext context,
        string refreshCookieToken,
        Profiler profiler,
        string traceId,
        string requestPath)
    {
        try
        {
            var tokenPair = await _tokenService.RefreshTokenAsync(refreshCookieToken);

            SsoCookieHelper.AppendAuthCookieWithExpiry(
                context.Response,
                context.Request,
                _configuration,
                _environment,
                tokenPair.AccessToken,
                tokenPair.AccessExpiresAtUtc);

            SsoCookieHelper.AppendRefreshCookie(
                context.Response,
                context.Request,
                _configuration,
                _environment,
                tokenPair.RefreshToken,
                tokenPair.RefreshExpiresAtUtc);

            SsoCookieHelper.ApplyNoStoreHeaders(context.Response);

            context.Request.Headers.Remove("Authorization");
            context.Request.Headers["X-User-Info"] = tokenPair.UserJson;

            // BR-09：更新當次請求的 sso_token 供 Nuxt SSR 等下游讀取，並徹底剝離 Refresh Cookie
            var activeAccessCookieName = SsoCookieHelper.GetCookieName(_configuration, context.Request, _environment);
            SsoCookieHelper.RewriteSsoTokenAndStripRefreshCookiesInRequestHeader(
                context.Request,
                tokenPair.AccessToken,
                activeAccessCookieName);

            _logger.Info(
                profiler.StopLog("[SSO_MIDDLEWARE_AUTO_REFRESH] TraceId: {0}, path: {1}, Idno: {2}, FamilyId: {3}"),
                traceId,
                requestPath,
                tokenPair.Idno,
                tokenPair.FamilyId);
            return true;
        }
        catch (GDException ex)
        {
            _logger.Warn(
                ex,
                "[SSO_REFRESH_FAIL] TraceId: {0}, 3B inline refresh rejected with code {1}. path={2}",
                traceId,
                ex.ErrorCode,
                requestPath);
            return false;
        }
    }

    private static void RedirectToLogin(HttpContext context, Profiler profiler, string traceId, string reasonPrefix)
    {
        var returnUrl = $"{context.Request.Path}{context.Request.QueryString}";
        var loginUrl = $"/Home/SsoLogin?returnUrl={Uri.EscapeDataString(returnUrl)}";

        _logger.Info(
            profiler.StopLog("{0}; TraceId: {1}, redirecting to SSO login page, returnUrl={2}"),
            reasonPrefix,
            traceId,
            returnUrl);
        context.Response.Redirect(loginUrl);
    }

    private static async Task WriteUnauthorizedJsonAsync(
        HttpContext context,
        GDExCode errorCode,
        Profiler profiler)
    {
        profiler.Stop();
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.ContentType = "application/json; charset=utf-8";
        SsoCookieHelper.ApplyNoStoreHeaders(context.Response);

        var response = new ResponseEntity(
            body: null,
            code: errorCode,
            execTime: profiler.ExecutionTime);

        await context.Response.WriteAsJsonAsync(response);
    }

    private static List<(string AuthHeader, string? RawToken)> BuildCandidateAuthHeaders(
        string primaryAuthHeader,
        string? primaryCookieToken,
        bool hasDuplicateCookie,
        HttpRequest request)
    {
        var candidates = new List<(string AuthHeader, string? RawToken)>
        {
            (primaryAuthHeader, primaryCookieToken)
        };

        if (!hasDuplicateCookie)
        {
            return candidates;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (!Util.IsEmpty(primaryCookieToken))
        {
            seen.Add(primaryCookieToken!);
        }

        var headerTokens = SsoCookieHelper.GetSsoTokenCookieValuesFromHeader(request);
        for (var i = headerTokens.Count - 1; i >= 0; i--)
        {
            var token = headerTokens[i];
            if (seen.Add(token))
            {
                candidates.Add(($"Bearer {token}", token));
            }
        }

        return candidates;
    }
}
