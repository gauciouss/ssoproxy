using gd.Core;
using gd.Util;
using NLog;
using ssoproxy.Core;
using ssoproxy.Filters;
using ssoproxy.Repository.Redis;
using ssoproxy.Services.Auth;

namespace ssoproxy.Middleware
{
    /// <summary>
    /// 全局防御中间件，用于处理所有传入的 HTTP 请求，确保请求符合安全要求。
    /// 用繁體中文描述：此中间件主要负责检查请求的路径是否需要进行身份验证，如果需要，则验证请求中的 Token 是否有效。若 Token 无效或缺失，则重定向用户到 SSO 登录页面。
    /// 主要功能包括：
    /// 1. 检查请求路径是否在免验证列表中，如果是，则直接放行请求。
    /// 2. 如果请求路径需要验证，则从请求头或 Cookie 中提取 Token，并调用 TokenService 进行验证。
    /// 3. 如果 Token 验证成功，则继续处理请求；如果验证失败，则重定向用户到 SSO 登录页面。
    /// 4. 记录请求处理的日志，包括请求路径、TraceId、Token 验证结果等信息，以便于后续的调试和问题排查。
    /// 5. 捕获并处理所有未预期的异常，返回 500 错误响应，并记录异常信息。
    /// 6. 使用 Profiler 记录请求处理的时间，以便于性能分析和优化。
    /// 7. 提供详细的日志记录，包括请求开始、请求结束、Token 验证结果、异常信息等，帮助开发人员和运维人员更好地理解系统的运行状态和问题。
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
        /// 調用中间件逻辑
        /// 邏輯說明：檢查請求是否符合免驗證條件，若不符合則驗證 Token
        /// </summary>
        /// <param name="context"></param>
<<<<<<< HEAD
        /// <returns></returns> <summary>
        /// </summary>
        /// <param name="context"></param>
=======
>>>>>>> nuxt4切版測試
        /// <returns></returns>
        public async Task InvokeAsync(HttpContext context)
        {
            var profiler = new Profiler();
            string traceId = context.TraceIdentifier;
            string requestPath = context.Request.Path.Value ?? string.Empty;
            _logger.Trace(profiler.StartLog("Processing request. TraceId: {0}, path: {1}"), traceId, requestPath);
            try
            {
                var pathValidator = context.RequestServices.GetRequiredService<IPathValidatorService>();

                if (pathValidator.IsBypassable(requestPath))
                {
                    _logger.Info(profiler.StopLog("Request processing completed successfully. TraceId: {0}, path: {1}"), traceId, requestPath);
                    await _next(context);
                    return;
                }

                // 取得 bypass ip，不用驗證 token（統一使用精確白名單比對，避免子字串誤判）
                string? bypassIP = _configuration["BypassIP"];
                string clientIP = HttpUtil.GetClientIp(context);
                _logger.Debug("client ip: {0}", clientIP);
                if (BypassIpFilter.IsIpAllowed(clientIP, bypassIP))
                {
                    _logger.Info("clientIP: {0} in ByPassIP: {1}", clientIP, bypassIP);
                    await _next(context);
                    return;
                }


                var authHeader = context.Request.Headers.Authorization.FirstOrDefault();
                var authenticatedFromCookie = false;
                string? activeCookieToken = null;
                if (Util.IsEmpty(authHeader) &&
                    SsoCookieHelper.TryGetSsoTokenCookie(context.Request, out var cookieToken))
                {
                    authenticatedFromCookie = true;
                    activeCookieToken = cookieToken;
                    authHeader = $"Bearer {cookieToken}";
                }

                _logger.Debug("authHeader: {0}", authHeader);

                if (Util.IsEmpty(authHeader))
                {
                    var returnUrl = $"{context.Request.Path}{context.Request.QueryString}";
                    var loginUrl = $"/Home/SsoLogin?returnUrl={Uri.EscapeDataString(returnUrl)}";

                    _logger.Info(profiler.StopLog("[SSO_MISSING_TOKEN] TraceId: {0}, request has no authentication token; redirecting to the SSO login page, returnUrl={1}"), traceId, returnUrl);
                    context.Response.Redirect(loginUrl);
                    return;
                }

                var hasSharedCookieDomain = !string.IsNullOrWhiteSpace(SsoCookieHelper.GetCookieDomain(_configuration, context.Request));
                var hasDuplicateCookie = authenticatedFromCookie && SsoCookieHelper.HasDuplicateSsoTokenCookie(context.Request);

                string? userJson = null;
                string? validatedToken = activeCookieToken;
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
                            lastTokenException = null;
                            break;
                        }
                    }
                    catch (GDException ex) when (
                        string.Equals(ex.ErrorCode, SsoProxyCode.InvalidToken.Code, StringComparison.Ordinal) ||
                        string.Equals(ex.ErrorCode, SsoProxyCode.TokenExpired.Code, StringComparison.Ordinal))
                    {
                        lastTokenException = ex;
                    }
                }

                if (!Util.IsEmpty(userJson))
                {
                    context.Request.Headers.Remove("Authorization");
                    context.Request.Headers["X-User-Info"] = userJson;

                    if (hasSharedCookieDomain && hasDuplicateCookie && !string.IsNullOrWhiteSpace(validatedToken))
                    {
                        // 偵測到同名 sso_token（歷史 Host-Only Cookie 殘留）：
                        // 1. 正規化轉發給下游（如 Nuxt SSR）的 Cookie Header，僅保留有效 Token
                        // 2. 下發刪除 Host-Only Cookie 指令，讓瀏覽器自動清除殘留（保留 .gd.com Cookie）
                        SsoCookieHelper.NormalizeDuplicateSsoTokenHeader(context.Request, validatedToken);
                        SsoCookieHelper.DeleteHostOnlyAuthCookie(context.Response, context.Request, _configuration, _environment);
                        _logger.Info("[SSO_COOKIE_HEAL] TraceId: {0}, purged stale host-only sso_token and normalized Cookie header for host {1}", traceId, context.Request.Host.Host);
                    }

                    _logger.Info(profiler.StopLog("[SSO_AUTH_SUCCESS] TraceId: {0}, path: {1}"), traceId, requestPath);
                    await _next(context);
                }
                else
                {
                    if (hasSharedCookieDomain && hasDuplicateCookie)
                    {
                        SsoCookieHelper.DeleteHostOnlyAuthCookie(context.Response, context.Request, _configuration, _environment);
                    }

                    var returnUrl = $"{context.Request.Path}{context.Request.QueryString}";
                    var loginUrl = $"/Home/SsoLogin?returnUrl={Uri.EscapeDataString(returnUrl)}";

                    var reason = lastTokenException is not null
                        ? $"token validation failed ({lastTokenException.Message})"
                        : "token expired or not found";
                    _logger.Info(profiler.StopLog("[SSO_AUTH_FAIL] TraceId: {0}, {1}; redirecting to the SSO login page, returnUrl={2}"), traceId, reason, returnUrl);
                    context.Response.Redirect(loginUrl);
                }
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
            if (!string.IsNullOrWhiteSpace(primaryCookieToken))
            {
                seen.Add(primaryCookieToken);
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
}
