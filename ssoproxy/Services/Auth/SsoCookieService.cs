using gd.Util;
using NLog;

namespace ssoproxy.Services.Auth;

/// <summary>
/// SSO Token Cookie 安全管理實作：預設採最小權限 Host-Only，Secure 模式下自動使用 __Host- 前綴。
/// </summary>
public sealed class SsoCookieService : ISsoCookieService
{
    public const string StandardCookieName = "sso_token";
    public const string HostPrefixedCookieName = "__Host-sso_token";

    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment _environment;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public SsoCookieService(IConfiguration configuration, IWebHostEnvironment environment)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    }

    public bool TryGetToken(HttpRequest request, out string? token)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Cookies.TryGetValue(HostPrefixedCookieName, out var hostToken) && !Util.IsEmpty(hostToken))
        {
            token = hostToken;
            return true;
        }

        if (request.Cookies.TryGetValue(StandardCookieName, out var standardToken) && !Util.IsEmpty(standardToken))
        {
            token = standardToken;
            return true;
        }

        token = null;
        return false;
    }

    public void AppendTokenCookie(HttpContext context, string token, int expiresInMinutes)
    {
        ArgumentNullException.ThrowIfNull(context);

        var isSecure = ShouldUseSecureCookie(context);
        var cookieDomain = ResolveCookieDomain(context);
        var cookieName = GetEffectiveCookieName(isSecure, cookieDomain);

        var options = new CookieOptions
        {
            HttpOnly = true,
            Secure = isSecure,
            SameSite = SameSiteMode.Lax,
            Expires = DateTimeOffset.UtcNow.AddMinutes(expiresInMinutes),
            Path = "/",
            Domain = cookieName.StartsWith("__Host-", StringComparison.Ordinal) ? null : cookieDomain
        };

        context.Response.Cookies.Append(cookieName, token, options);
    }

    public void DeleteTokenCookie(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var isSecure = ShouldUseSecureCookie(context);
        var cookieDomain = ResolveCookieDomain(context);

        // 1. 清除目前設定範圍的標準 Cookie（若有 Domain 則同步清掉 Host-Only 殘留）
        context.Response.Cookies.Delete(StandardCookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = isSecure,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Domain = cookieDomain
        });

        if (!Util.IsEmpty(cookieDomain))
        {
            context.Response.Cookies.Delete(StandardCookieName, new CookieOptions
            {
                HttpOnly = true,
                Secure = isSecure,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                Domain = null
            });
        }

        // 2. 清除 __Host- 前綴 Cookie（RFC 6265bis 規定必須 Secure=true, Path="/", Domain=null）
        if (isSecure || context.Request.Cookies.ContainsKey(HostPrefixedCookieName))
        {
            context.Response.Cookies.Delete(HostPrefixedCookieName, new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                Domain = null
            });
        }
    }

    public string GetEffectiveCookieName(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var isSecure = ShouldUseSecureCookie(context);
        var cookieDomain = ResolveCookieDomain(context);
        return GetEffectiveCookieName(isSecure, cookieDomain);
    }

    public string? ResolveCookieDomain(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var configuredDomain = _configuration["SsoCookieDomain"];
        if (Util.IsEmpty(configuredDomain))
        {
            return null;
        }

        var normalizedDomain = configuredDomain!.Trim().TrimStart('.');
        if (Util.IsEmpty(normalizedDomain) || !normalizedDomain.Contains('.', StringComparison.Ordinal))
        {
            return null;
        }

        // 最小權限原則：僅允許 Security:AllowedCookieDomains 白名單內明確核准的網域跨子網域共享 Cookie
        var allowedDomains = _configuration.GetSection("Security:AllowedCookieDomains").Get<string[]>() ?? Array.Empty<string>();
        var isAllowlisted = allowedDomains.Any(d =>
            !Util.IsEmpty(d) &&
            string.Equals(d.Trim().TrimStart('.'), normalizedDomain, StringComparison.OrdinalIgnoreCase));

        if (!isAllowlisted)
        {
            _logger.Warn(
                "[SSO_COOKIE_SCOPE_RESTRICTED] Configured SsoCookieDomain '{ConfiguredDomain}' is not in Security:AllowedCookieDomains; falling back to host-only cookie.",
                configuredDomain);
            return null;
        }

        var host = context.Request.Host.Host;
        if (Util.IsEmpty(host))
        {
            return null;
        }

        var hostMatches = host.Equals(normalizedDomain, StringComparison.OrdinalIgnoreCase) ||
                          host.EndsWith($".{normalizedDomain}", StringComparison.OrdinalIgnoreCase);

        return hostMatches ? normalizedDomain : null;
    }

    public bool ShouldUseSecureCookie(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var configured = _configuration.GetValue<bool?>("Security:RequireSecureCookie");
        if (configured.HasValue)
        {
            return configured.Value;
        }

        return context.Request.IsHttps || !_environment.IsDevelopment();
    }

    private static string GetEffectiveCookieName(bool isSecure, string? cookieDomain)
    {
        // 無跨子網域需求且為 Secure 時，強制採用 __Host- 前綴 Cookie 防止子網域 Cookie Tossing
        return isSecure && Util.IsEmpty(cookieDomain)
            ? HostPrefixedCookieName
            : StandardCookieName;
    }
}
