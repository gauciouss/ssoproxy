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
    /// 取得請求 Cookie Header 中所有非空的 sso_token 值（保留原始順序）。
    /// </summary>
    public static IReadOnlyList<string> GetSsoTokenCookieValuesFromHeader(HttpRequest request)
    {
        var values = new List<string>();
        foreach (var headerValue in request.Headers.Cookie)
        {
            if (string.IsNullOrWhiteSpace(headerValue))
            {
                continue;
            }

            foreach (var segment in headerValue.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var eqIndex = segment.IndexOf('=');
                if (eqIndex <= 0)
                {
                    continue;
                }

                var name = segment[..eqIndex].Trim();
                if (!string.Equals(name, DefaultCookieName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = segment[(eqIndex + 1)..].Trim();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    values.Add(value);
                }
            }
        }

        return values;
    }

    /// <summary>
    /// 檢查請求是否包含多筆同名 sso_token Cookie（例如歷史殘留的 Host-Only Cookie 與跨子網域 Cookie 並存）。
    /// </summary>
    public static bool HasDuplicateSsoTokenCookie(HttpRequest request)
    {
        return GetSsoTokenCookieValuesFromHeader(request).Count > 1;
    }

    /// <summary>
    /// 將重複的 sso_token Cookie Header 正規化，只保留本次通過驗證的有效 Token，避免下游（如 Nuxt SSR）解析到過期的 Host-Only Cookie。
    /// </summary>
    public static void NormalizeDuplicateSsoTokenHeader(HttpRequest request, string activeToken)
    {
        if (string.IsNullOrWhiteSpace(activeToken))
        {
            return;
        }

        var keptPairs = new List<string>();
        foreach (var headerValue in request.Headers.Cookie)
        {
            if (string.IsNullOrWhiteSpace(headerValue))
            {
                continue;
            }

            foreach (var segment in headerValue.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var eqIndex = segment.IndexOf('=');
                if (eqIndex > 0)
                {
                    var name = segment[..eqIndex].Trim();
                    if (string.Equals(name, DefaultCookieName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                keptPairs.Add(segment);
            }
        }

        keptPairs.Add($"{DefaultCookieName}={activeToken}");
        request.Headers.Cookie = string.Join("; ", keptPairs);
    }

    /// <summary>
    /// 僅刪除當前 Host 的 Host-Only sso_token Cookie，不動跨子網域（例如 .gd.com）Cookie。
    /// </summary>
    public static void DeleteHostOnlyAuthCookie(
        HttpResponse response,
        HttpRequest request,
        IConfiguration? configuration,
        IWebHostEnvironment? environment = null)
    {
        var secure = ShouldUseSecureCookie(configuration, request, environment);
        response.Cookies.Delete(DefaultCookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Lax,
            Path = "/"
        });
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

        if (!string.IsNullOrWhiteSpace(domain))
        {
            // 寫入跨子網域 Cookie 前，順便清除當前 Host 可能殘留的舊 Host-Only sso_token
            DeleteHostOnlyAuthCookie(response, request, configuration, environment);
        }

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
