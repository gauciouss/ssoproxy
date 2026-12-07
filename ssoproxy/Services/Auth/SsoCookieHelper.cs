namespace ssoproxy.Services.Auth;

/// <summary>
/// 統一管理 SSO Token Cookie 的寫入、讀取與刪除，落實最小網域範圍（預設 Host-Only）與選擇性 __Host- 前綴安全防護。
/// </summary>
internal static class SsoCookieHelper
{
    public const string DefaultCookieName = "sso_token";
    public const string HostPrefixCookieName = "__Host-sso_token";

    /// <summary>
    /// 判斷是否使用 Secure Cookie
    /// </summary>
    /// <param name="configuration"></param>
    /// <param name="request"></param>
    /// <param name="environment"></param>
    /// <returns></returns>
    public static bool ShouldUseSecureCookie(
        IConfiguration? configuration,
        HttpRequest request,
        IWebHostEnvironment? environment = null)
    {
        var configured = configuration?.GetValue<bool?>("Security:RequireSecureCookie");
        if (configured.HasValue)
        {
            return configured.Value;
        }

        return request.IsHttps || (environment is not null && !environment.IsDevelopment());
    }

    /// <summary>
    /// 取得 CookieDomain
    /// </summary>
    /// <param name="configuration"></param>
    /// <param name="request"></param>
    /// <returns></returns>
    public static string? GetCookieDomain(IConfiguration? configuration, HttpRequest request)
    {
        var configuredDomain = configuration?["SsoCookieDomain"]?.Trim();
        if (string.IsNullOrWhiteSpace(configuredDomain))
        {
            return null;
        }

        var normalizedDomain = configuredDomain.TrimStart('.');
        if (!normalizedDomain.Contains('.', StringComparison.Ordinal))
        {
            return null;
        }

        var host = request.Host.Host;
        if (string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        return host.Equals(normalizedDomain, StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith($".{normalizedDomain}", StringComparison.OrdinalIgnoreCase)
            ? configuredDomain
            : null;
    }

    /// <summary>
    /// 取得 CookieName
    /// </summary>
    /// <param name="configuration"></param>
    /// <param name="request"></param>
    /// <param name="environment"></param>
    /// <returns></returns>
    public static string GetCookieName(
        IConfiguration? configuration,
        HttpRequest request,
        IWebHostEnvironment? environment = null)
    {
        var useHostPrefix = configuration?.GetValue<bool>("Security:UseHostPrefixCookie") == true;
        if (useHostPrefix &&
            GetCookieDomain(configuration, request) is null &&
            ShouldUseSecureCookie(configuration, request, environment))
        {
            return HostPrefixCookieName;
        }

        return DefaultCookieName;
    }

    /// <summary>
    /// 嘗試取得 SSO Token Cookie
    /// </summary>
    /// <param name="request"></param>
    /// <param name="token"></param>
    /// <returns></returns>
    public static bool TryGetSsoTokenCookie(HttpRequest request, out string? token)
    {
        if (request.Cookies.TryGetValue(HostPrefixCookieName, out var hostPrefixedToken) &&
            !string.IsNullOrWhiteSpace(hostPrefixedToken))
        {
            token = hostPrefixedToken;
            return true;
        }

        if (request.Cookies.TryGetValue(DefaultCookieName, out var defaultToken) &&
            !string.IsNullOrWhiteSpace(defaultToken))
        {
            token = defaultToken;
            return true;
        }

        token = null;
        return false;
    }

    /// <summary>
    /// 將 Token 設定到 Cookie 中
    /// </summary>
    /// <param name="response"></param>
    /// <param name="request"></param>
    /// <param name="configuration"></param>
    /// <param name="environment"></param>
    /// <param name="token"></param>
    /// <param name="expiresInMinutes"></param>
    public static void AppendAuthCookie(
        HttpResponse response,
        HttpRequest request,
        IConfiguration? configuration,
        IWebHostEnvironment? environment,
        string token,
        int expiresInMinutes)
    {
        var secure = ShouldUseSecureCookie(configuration, request, environment);
        var cookieName = GetCookieName(configuration, request, environment);
        var domain = string.Equals(cookieName, HostPrefixCookieName, StringComparison.Ordinal)
            ? null
            : GetCookieDomain(configuration, request);

        response.Cookies.Append(cookieName, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Lax,
            Expires = DateTimeOffset.UtcNow.AddMinutes(expiresInMinutes),
            Path = "/",
            Domain = domain
        });
    }

    /// <summary>
    /// 刪除 Auth Cookie
    /// </summary>
    /// <param name="response"></param>
    /// <param name="request"></param>
    /// <param name="configuration"></param>
    /// <param name="environment"></param>
    public static void DeleteAuthCookie(
        HttpResponse response,
        HttpRequest request,
        IConfiguration? configuration,
        IWebHostEnvironment? environment = null)
    {
        var secure = ShouldUseSecureCookie(configuration, request, environment);
        var configuredDomain = GetCookieDomain(configuration, request);

        response.Cookies.Delete(DefaultCookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Lax,
            Path = "/"
        });

        if (!string.IsNullOrWhiteSpace(configuredDomain))
        {
            response.Cookies.Delete(DefaultCookieName, new CookieOptions
            {
                HttpOnly = true,
                Secure = secure,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                Domain = configuredDomain
            });
        }

        response.Cookies.Delete(HostPrefixCookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/"
        });
    }
}
