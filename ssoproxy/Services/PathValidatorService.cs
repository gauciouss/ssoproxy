using System.Text.Json;
using System.Text.RegularExpressions;

namespace ssoproxy.Services.Auth;

public class PathValidatorService : IPathValidatorService
{
    private readonly List<Regex> _whitelistRegexList;

    // 登入頁面、換發與提交請求的綠色通道路徑
    private static readonly string[] SsoLoginPaths = new[]
    {
        "/Home/SsoLogin",
        "/Home/Error",
        "/Home/SubmitSsoLogin",
        "/Login/SubmitSsoLogin",
        "/Logout",
        "/api/Token",
        "/api/Token/",
        "/api/auth",
        "/api/auth/",
        "/api/auth/token",
        "/api/auth/token/",
        "/api/auth/refresh",
        "/api/auth/refresh/",
        "/api/auth/logout",
        "/api/auth/me",
        "/api/auth/me/"
    };

    private static readonly string[] StaticAssetPrefixes = new[]
    {
        "/css/",
        "/js/",
        "/lib/"
    };

    public PathValidatorService(IConfiguration configuration)
    {
        // 從組態載入白名單 Patterns 並預先編譯 (提升執行期效能)
        var whitelistPatterns = LoadWhitelistPatterns(configuration);
        _whitelistRegexList = whitelistPatterns
            .Select(p => new Regex(p, RegexOptions.Compiled | RegexOptions.IgnoreCase))
            .ToList();
    }

    private static IReadOnlyList<string> LoadWhitelistPatterns(IConfiguration configuration)
    {
        var section = configuration.GetSection("SsoWhitelist");
        var configuredArray = section.Get<string[]>();
        if (configuredArray is { Length: > 0 })
        {
            return configuredArray
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .ToArray();
        }

        var rawValue = section.Value?.Trim();
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return Array.Empty<string>();
        }

        if (rawValue.StartsWith('['))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<string[]>(rawValue);
                if (parsed is { Length: > 0 })
                {
                    return parsed
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Select(p => p.Trim())
                        .ToArray();
                }
            }
            catch (JsonException)
            {
                return Array.Empty<string>();
            }

            return Array.Empty<string>();
        }

        return new[] { rawValue };
    }

    public bool IsBypassable(string requestPath)
    {
        if (string.IsNullOrEmpty(requestPath))
        {
            return false;
        }

        // 1. 優先檢查是否屬於登入相關綠色通道 (避免無窮重導向)
        if (SsoLoginPaths.Any(p => requestPath.Equals(p, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (StaticAssetPrefixes.Any(prefix => requestPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        // 2. 檢查是否命中 appsettings 中的白名單 Regex 規則
        return _whitelistRegexList.Any(regex => regex.IsMatch(requestPath));
    }
}
