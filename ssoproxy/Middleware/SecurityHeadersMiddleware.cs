using Yarp.ReverseProxy.Model;

namespace ssoproxy.Middleware;

/// <summary>
/// 統一補齊 HTTP 安全回應標頭並移除伺服器指紋標頭（Server / X-Powered-By），且不覆寫下游已設定的 CSP。
/// </summary>
public sealed class SecurityHeadersMiddleware
{
    public const string DefaultCsp =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline' https://cdn.jsdelivr.net; " +
        "img-src 'self' data:; font-src 'self' https://cdn.jsdelivr.net; connect-src 'self'; " +
        "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    public const string DefaultProxyCsp = "frame-ancestors 'none'";

    private readonly RequestDelegate _next;
    private readonly bool _enabled;
    private readonly string _xFrameOptions;
    private readonly string _referrerPolicy;
    private readonly string _permissionsPolicy;
    private readonly string _contentSecurityPolicy;
    private readonly string _proxyContentSecurityPolicy;

    public SecurityHeadersMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        ArgumentNullException.ThrowIfNull(configuration);

        _enabled = configuration.GetValue<bool?>("Security:Headers:Enabled") ?? true;
        _xFrameOptions = GetConfiguredOrDefault(configuration["Security:Headers:XFrameOptions"], "DENY");
        _referrerPolicy = GetConfiguredOrDefault(configuration["Security:Headers:ReferrerPolicy"], "strict-origin-when-cross-origin");
        _permissionsPolicy = GetConfiguredOrDefault(configuration["Security:Headers:PermissionsPolicy"], "geolocation=(), microphone=(), camera=()");
        _contentSecurityPolicy = GetConfiguredOrDefault(configuration["Security:Headers:ContentSecurityPolicy"], DefaultCsp);
        _proxyContentSecurityPolicy = GetConfiguredOrDefault(configuration["Security:Headers:ProxyContentSecurityPolicy"], DefaultProxyCsp);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!_enabled)
        {
            await _next(context);
            return;
        }

        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;

            headers.Remove("Server");
            headers.Remove("X-Powered-By");

            headers["X-Content-Type-Options"] = "nosniff";

            var isProxiedRequest = context.Features.Get<IReverseProxyFeature>() is not null ||
                                   context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>() is not null;
            var cspToApply = isProxiedRequest ? _proxyContentSecurityPolicy : _contentSecurityPolicy;

            SetIfAbsent(headers, "X-Frame-Options", _xFrameOptions);
            SetIfAbsent(headers, "Referrer-Policy", _referrerPolicy);
            SetIfAbsent(headers, "Permissions-Policy", _permissionsPolicy);
            SetIfAbsent(headers, "Content-Security-Policy", cspToApply);

            return Task.CompletedTask;
        });

        await _next(context);
    }

    private static string GetConfiguredOrDefault(string? configuredValue, string fallback)
    {
        return configuredValue is null ? fallback : configuredValue.Trim();
    }

    private static void SetIfAbsent(IHeaderDictionary headers, string headerName, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (!headers.ContainsKey(headerName))
        {
            headers[headerName] = value;
        }
    }
}
