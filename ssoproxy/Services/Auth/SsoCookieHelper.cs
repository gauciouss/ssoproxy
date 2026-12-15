using gd.Util;

namespace ssoproxy.Services.Auth;

/// <summary>
/// 統一管理 SSO Access Token 與 Refresh Token Cookie 的寫入、讀取、刪除與下游隔離。
/// 落實最小網域範圍（預設 Host-Only）與選擇性 __Host- 前綴安全防護。
/// </summary>
internal static class SsoCookieHelper
{
    public const string DefaultCookieName = "sso_token";
    public const string HostPrefixCookieName = "__Host-sso_token";
    public const string DefaultRefreshCookieName = "sso_refresh_token";
    public const string HostPrefixRefreshCookieName = "__Host-sso_refresh_token";

    /// <summary>
    /// 判斷是否使用 Secure Cookie
    /// </summary>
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
    public static string? GetCookieDomain(IConfiguration? configuration, HttpRequest request)
    {
        var configuredDomain = configuration?["SsoCookieDomain"]?.Trim();
        if (Util.IsEmpty(configuredDomain))
        {
            return null;
        }

        var normalizedDomain = configuredDomain!.TrimStart('.');
        if (!normalizedDomain.Contains('.', StringComparison.Ordinal))
        {
            return null;
        }

        var host = request.Host.Host;
        if (Util.IsEmpty(host))
        {
            return null;
        }

        return host.Equals(normalizedDomain, StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith($".{normalizedDomain}", StringComparison.OrdinalIgnoreCase)
            ? configuredDomain
            : null;
    }

    /// <summary>
    /// 取得 Access Token Cookie 名稱
    /// </summary>
    public static string GetCookieName(
        IConfiguration? configuration,
        HttpRequest request,
        IWebHostEnvironment? environment = null)
    {
        return ShouldUseHostPrefix(configuration, request, environment)
            ? HostPrefixCookieName
            : DefaultCookieName;
    }

    /// <summary>
    /// 取得 Refresh Token Cookie 名稱
    /// </summary>
    public static string GetRefreshCookieName(
        IConfiguration? configuration,
        HttpRequest request,
        IWebHostEnvironment? environment = null)
    {
        return ShouldUseHostPrefix(configuration, request, environment)
            ? HostPrefixRefreshCookieName
            : DefaultRefreshCookieName;
    }

    /// <summary>
    /// 嘗試取得 SSO Access Token Cookie
    /// </summary>
    public static bool TryGetSsoTokenCookie(HttpRequest request, out string? token)
    {
        if (request.Cookies.TryGetValue(HostPrefixCookieName, out var hostPrefixedToken) &&
            !Util.IsEmpty(hostPrefixedToken))
        {
            token = hostPrefixedToken;
            return true;
        }

        if (request.Cookies.TryGetValue(DefaultCookieName, out var defaultToken) &&
            !Util.IsEmpty(defaultToken))
        {
            token = defaultToken;
            return true;
        }

        token = null;
        return false;
    }

    /// <summary>
    /// 嘗試取得 SSO Refresh Token Cookie
    /// </summary>
    public static bool TryGetSsoRefreshTokenCookie(HttpRequest request, out string? refreshToken)
    {
        if (request.Cookies.TryGetValue(HostPrefixRefreshCookieName, out var hostPrefixedToken) &&
            !Util.IsEmpty(hostPrefixedToken))
        {
            refreshToken = hostPrefixedToken;
            return true;
        }

        if (request.Cookies.TryGetValue(DefaultRefreshCookieName, out var defaultToken) &&
            !Util.IsEmpty(defaultToken))
        {
            refreshToken = defaultToken;
            return true;
        }

        refreshToken = null;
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
            if (Util.IsEmpty(headerValue))
            {
                continue;
            }

            foreach (var segment in headerValue!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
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
                if (!Util.IsEmpty(value))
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
        if (Util.IsEmpty(activeToken))
        {
            return;
        }

        var keptPairs = new List<string>();
        foreach (var headerValue in request.Headers.Cookie)
        {
            if (Util.IsEmpty(headerValue))
            {
                continue;
            }

            foreach (var segment in headerValue!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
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
    /// 自轉發給下游的請求 Cookie Header 中完全剝離 sso_refresh_token 與 __Host-sso_refresh_token，防止下游應用程式接觸 Refresh Token。
    /// </summary>
    public static void StripRefreshCookiesFromRequestHeader(HttpRequest request)
    {
        if (request.Headers.Cookie.Count == 0)
        {
            return;
        }

        var keptPairs = new List<string>();
        var stripped = false;

        foreach (var headerValue in request.Headers.Cookie)
        {
            if (Util.IsEmpty(headerValue))
            {
                continue;
            }

            foreach (var segment in headerValue!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var eqIndex = segment.IndexOf('=');
                if (eqIndex > 0)
                {
                    var name = segment[..eqIndex].Trim();
                    if (IsRefreshCookieName(name))
                    {
                        stripped = true;
                        continue;
                    }
                }

                keptPairs.Add(segment);
            }
        }

        if (!stripped)
        {
            return;
        }

        if (keptPairs.Count == 0)
        {
            request.Headers.Remove("Cookie");
        }
        else
        {
            request.Headers.Cookie = string.Join("; ", keptPairs);
        }
    }

    /// <summary>
    /// 於子模式 3B 現場續期後，將當次轉發請求之 sso_token 改寫為最新 Access Token，並同步剝離所有 Refresh Token Cookie。
    /// </summary>
    public static void RewriteSsoTokenAndStripRefreshCookiesInRequestHeader(
        HttpRequest request,
        string newAccessToken,
        string? accessCookieName = null)
    {
        if (Util.IsEmpty(newAccessToken))
        {
            StripRefreshCookiesFromRequestHeader(request);
            return;
        }

        var targetCookieName = Util.IsEmpty(accessCookieName) ? DefaultCookieName : accessCookieName!;
        var keptPairs = new List<string>();

        foreach (var headerValue in request.Headers.Cookie)
        {
            if (Util.IsEmpty(headerValue))
            {
                continue;
            }

            foreach (var segment in headerValue!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var eqIndex = segment.IndexOf('=');
                if (eqIndex > 0)
                {
                    var name = segment[..eqIndex].Trim();
                    if (IsAccessCookieName(name) || IsRefreshCookieName(name))
                    {
                        continue;
                    }
                }

                keptPairs.Add(segment);
            }
        }

        keptPairs.Add($"{targetCookieName}={newAccessToken}");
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
    /// 僅刪除當前 Host 的 Host-Only sso_refresh_token Cookie，不動跨子網域 Cookie。
    /// </summary>
    public static void DeleteHostOnlyRefreshCookie(
        HttpResponse response,
        HttpRequest request,
        IConfiguration? configuration,
        IWebHostEnvironment? environment = null)
    {
        var secure = ShouldUseSecureCookie(configuration, request, environment);
        response.Cookies.Delete(DefaultRefreshCookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Lax,
            Path = "/"
        });
    }

    /// <summary>
    /// 將 Access Token 設定到 Cookie 中（依分鐘數計算過期時間）
    /// </summary>
    public static void AppendAuthCookie(
        HttpResponse response,
        HttpRequest request,
        IConfiguration? configuration,
        IWebHostEnvironment? environment,
        string token,
        int expiresInMinutes)
    {
        AppendAuthCookieWithExpiry(
            response,
            request,
            configuration,
            environment,
            token,
            DateTimeOffset.UtcNow.AddMinutes(expiresInMinutes));
    }

    /// <summary>
    /// 將 Access Token 設定到 Cookie 中（指定絕對 UTC 過期時間）
    /// </summary>
    public static void AppendAuthCookieWithExpiry(
        HttpResponse response,
        HttpRequest request,
        IConfiguration? configuration,
        IWebHostEnvironment? environment,
        string token,
        DateTimeOffset expiresAtUtc)
    {
        var secure = ShouldUseSecureCookie(configuration, request, environment);
        var cookieName = GetCookieName(configuration, request, environment);
        var domain = string.Equals(cookieName, HostPrefixCookieName, StringComparison.Ordinal)
            ? null
            : GetCookieDomain(configuration, request);

        if (!Util.IsEmpty(domain))
        {
            // 寫入跨子網域 Cookie 前，順便清除當前 Host 可能殘留的舊 Host-Only sso_token
            DeleteHostOnlyAuthCookie(response, request, configuration, environment);
        }

        response.Cookies.Append(cookieName, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Lax,
            Expires = expiresAtUtc,
            Path = "/",
            Domain = domain
        });
    }

    /// <summary>
    /// 將 Refresh Token 設定到 Cookie 中（指定固定絕對 UTC 過期時間）
    /// </summary>
    public static void AppendRefreshCookie(
        HttpResponse response,
        HttpRequest request,
        IConfiguration? configuration,
        IWebHostEnvironment? environment,
        string refreshToken,
        DateTimeOffset expiresAtUtc)
    {
        if (Util.IsEmpty(refreshToken))
        {
            return;
        }

        var secure = ShouldUseSecureCookie(configuration, request, environment);
        var cookieName = GetRefreshCookieName(configuration, request, environment);
        var domain = string.Equals(cookieName, HostPrefixRefreshCookieName, StringComparison.Ordinal)
            ? null
            : GetCookieDomain(configuration, request);

        if (!Util.IsEmpty(domain))
        {
            DeleteHostOnlyRefreshCookie(response, request, configuration, environment);
        }

        response.Cookies.Append(cookieName, refreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Lax,
            Expires = expiresAtUtc,
            Path = "/",
            Domain = domain
        });
    }

    /// <summary>
    /// 刪除 Access Token Cookie
    /// </summary>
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

        if (!Util.IsEmpty(configuredDomain))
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

    /// <summary>
    /// 刪除 Refresh Token Cookie
    /// </summary>
    public static void DeleteRefreshCookie(
        HttpResponse response,
        HttpRequest request,
        IConfiguration? configuration,
        IWebHostEnvironment? environment = null)
    {
        var secure = ShouldUseSecureCookie(configuration, request, environment);
        var configuredDomain = GetCookieDomain(configuration, request);

        response.Cookies.Delete(DefaultRefreshCookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Lax,
            Path = "/"
        });

        if (!Util.IsEmpty(configuredDomain))
        {
            response.Cookies.Delete(DefaultRefreshCookieName, new CookieOptions
            {
                HttpOnly = true,
                Secure = secure,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                Domain = configuredDomain
            });
        }

        response.Cookies.Delete(HostPrefixRefreshCookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/"
        });
    }

    /// <summary>
    /// 同時刪除 Access Token 與 Refresh Token Cookie
    /// </summary>
    public static void DeleteAllAuthCookies(
        HttpResponse response,
        HttpRequest request,
        IConfiguration? configuration,
        IWebHostEnvironment? environment = null)
    {
        DeleteAuthCookie(response, request, configuration, environment);
        DeleteRefreshCookie(response, request, configuration, environment);
    }

    /// <summary>
    /// 為簽發、刷新或錯誤回應加上禁止快取標頭（BR-12）。
    /// </summary>
    public static void ApplyNoStoreHeaders(HttpResponse response)
    {
        response.Headers.CacheControl = "no-store";
        response.Headers.Pragma = "no-cache";
    }

    private static bool ShouldUseHostPrefix(
        IConfiguration? configuration,
        HttpRequest request,
        IWebHostEnvironment? environment)
    {
        var useHostPrefix = configuration?.GetValue<bool>("Security:UseHostPrefixCookie") == true;
        return useHostPrefix &&
               GetCookieDomain(configuration, request) is null &&
               ShouldUseSecureCookie(configuration, request, environment);
    }

    private static bool IsAccessCookieName(string name)
    {
        return string.Equals(name, DefaultCookieName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, HostPrefixCookieName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRefreshCookieName(string name)
    {
        return string.Equals(name, DefaultRefreshCookieName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, HostPrefixRefreshCookieName, StringComparison.OrdinalIgnoreCase);
    }
}
