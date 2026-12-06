namespace ssoproxy.Services.Auth;

/// <summary>
/// 驗證以 Cookie 攜帶憑證的瀏覽器 API 請求是否來自同源（或明確允許的 CSRF 來源），防範跨站請求偽造（CSRF）。
/// </summary>
internal static class CookieCsrfValidator
{
    public static bool IsSameOriginRequest(HttpRequest request, IConfiguration? configuration = null)
    {
        if (request is null || !request.Host.HasValue)
        {
            return false;
        }

        var secFetchSite = request.Headers["Sec-Fetch-Site"].FirstOrDefault();
        if (string.Equals(secFetchSite?.Trim(), "cross-site", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var originHeader = request.Headers.Origin.FirstOrDefault();
        var refererHeader = request.Headers.Referer.FirstOrDefault();
        var rawSource = !string.IsNullOrWhiteSpace(originHeader) ? originHeader : refererHeader;

        if (string.IsNullOrWhiteSpace(rawSource) ||
            string.Equals(rawSource.Trim(), "null", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!Uri.TryCreate(rawSource.Trim(), UriKind.Absolute, out var sourceUri))
        {
            return false;
        }

        if (!string.Equals(sourceUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(sourceUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (request.IsHttps &&
            !string.Equals(sourceUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var requestScheme = string.IsNullOrWhiteSpace(request.Scheme)
            ? (request.IsHttps ? Uri.UriSchemeHttps : Uri.UriSchemeHttp)
            : request.Scheme;
        var requestPort = request.Host.Port ?? GetDefaultPort(requestScheme);
        var sourcePort = sourceUri.IsDefaultPort ? GetDefaultPort(sourceUri.Scheme) : sourceUri.Port;

        if (string.Equals(sourceUri.Scheme, requestScheme, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(sourceUri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase) &&
            sourcePort == requestPort)
        {
            return true;
        }

        if (configuration is null)
        {
            return false;
        }

        var allowedOrigins = configuration.GetSection("Security:AllowedCsrfOrigins").Get<string[]>();
        if (allowedOrigins is null || allowedOrigins.Length == 0)
        {
            return false;
        }

        foreach (var allowed in allowedOrigins)
        {
            if (string.IsNullOrWhiteSpace(allowed) ||
                !Uri.TryCreate(allowed.Trim(), UriKind.Absolute, out var allowedUri))
            {
                continue;
            }

            if (request.IsHttps &&
                !string.Equals(allowedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var allowedPort = allowedUri.IsDefaultPort ? GetDefaultPort(allowedUri.Scheme) : allowedUri.Port;
            if (string.Equals(sourceUri.Scheme, allowedUri.Scheme, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(sourceUri.Host, allowedUri.Host, StringComparison.OrdinalIgnoreCase) &&
                sourcePort == allowedPort)
            {
                return true;
            }
        }

        return false;
    }

    private static int GetDefaultPort(string scheme)
    {
        return string.Equals(scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443 : 80;
    }
}
