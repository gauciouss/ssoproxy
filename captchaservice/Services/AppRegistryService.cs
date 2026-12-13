using System.Net;
using System.Security.Cryptography;
using System.Text;
using captchaservice.Core;
using gd.Core;
using gd.Util;
using NLog;

namespace captchaservice.Services;

public sealed class AppRegistryService : IAppRegistryService
{
    private readonly CaptchaServiceOptions _options;
    private readonly Dictionary<string, CaptchaAppConfig> _appsById;
    private readonly List<(string NormalizedAppId, bool Enabled, byte[] ApiKeyBytes)> _apiKeyEntries;
    private readonly List<IPAddress> _trustedProxies;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public AppRegistryService(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        _options = configuration.GetSection(CaptchaServiceOptions.SectionName).Get<CaptchaServiceOptions>()
            ?? new CaptchaServiceOptions();

        _appsById = new Dictionary<string, CaptchaAppConfig>(StringComparer.Ordinal);
        _apiKeyEntries = [];

        foreach (var app in _options.Apps)
        {
            if (StringUtil.IsNullOrWhiteSpace(app.AppId))
            {
                continue;
            }

            var normalizedAppId = NormalizeIdentifier(app.AppId);
            _appsById[normalizedAppId] = app;

            if (!StringUtil.IsNullOrWhiteSpace(app.ApiKey))
            {
                _apiKeyEntries.Add((normalizedAppId, app.Enabled, Encoding.UTF8.GetBytes(app.ApiKey.Trim())));
            }
        }

        _trustedProxies = [];
        foreach (var proxy in _options.TrustedProxies)
        {
            if (!StringUtil.IsNullOrWhiteSpace(proxy) && IPAddress.TryParse(proxy.Trim(), out var parsed))
            {
                _trustedProxies.Add(parsed);
            }
        }
    }

    public ResolvedAppScene ResolveAppAndScene(string? appId, string? scene)
    {
        var profiler = new Profiler(nameof(AppRegistryService));
        _logger.Trace(profiler.StartLog("ResolveAppAndScene appId={AppId}, scene={Scene}"), appId, scene);

        if (StringUtil.IsNullOrWhiteSpace(appId))
        {
            _logger.Warn(profiler.StopLog("[CAPTCHA_GEN_REJECTED] Missing appId."));
            throw new GDException(CaptchaExCode.InvalidAppId);
        }

        var normalizedAppId = NormalizeIdentifier(appId!);
        if (!_appsById.TryGetValue(normalizedAppId, out var appConfig) || !appConfig.Enabled)
        {
            _logger.Warn(profiler.StopLog("[CAPTCHA_GEN_REJECTED] Unregistered or disabled appId={AppId}."), normalizedAppId);
            throw new GDException(CaptchaExCode.InvalidAppId);
        }

        var rawScene = StringUtil.IsNullOrWhiteSpace(scene) ? appConfig.DefaultScene : scene;
        if (StringUtil.IsNullOrWhiteSpace(rawScene))
        {
            _logger.Warn(profiler.StopLog("[CAPTCHA_GEN_REJECTED] Missing scene for appId={AppId}."), normalizedAppId);
            throw new GDException(CaptchaExCode.InvalidScene);
        }

        var normalizedScene = NormalizeIdentifier(rawScene!);
        var isSceneAllowed = appConfig.AllowedScenes.Any(s =>
            !StringUtil.IsNullOrWhiteSpace(s) &&
            string.Equals(NormalizeIdentifier(s), normalizedScene, StringComparison.Ordinal));

        if (!isSceneAllowed)
        {
            _logger.Warn(profiler.StopLog("[CAPTCHA_GEN_REJECTED] Disallowed scene={Scene} for appId={AppId}."), normalizedScene, normalizedAppId);
            throw new GDException(CaptchaExCode.InvalidScene);
        }

        var resolved = new ResolvedAppScene(appConfig, normalizedAppId, normalizedScene);
        _logger.Trace(profiler.StopLog("ResolveAppAndScene resolved appId={AppId}, scene={Scene}"), normalizedAppId, normalizedScene);
        return resolved;
    }

    public ApiKeyAuthResult AuthenticateApiKey(string? providedApiKey)
    {
        var profiler = new Profiler(nameof(AppRegistryService));
        _logger.Trace(profiler.StartLog("AuthenticateApiKey key=[REDACTED]"));

        if (StringUtil.IsNullOrWhiteSpace(providedApiKey))
        {
            _logger.Warn(profiler.StopLog("[CAPTCHA_AUTH_FAIL] Missing X-Api-Key header."));
            return new ApiKeyAuthResult(false, null, false);
        }

        var candidateBytes = Encoding.UTF8.GetBytes(providedApiKey!.Trim());
        string? matchedAppId = null;
        var matchedEnabled = false;

        // 逐一以常數時間比對所有金鑰，不提前中斷以降低時序側通道資訊洩漏
        foreach (var entry in _apiKeyEntries)
        {
            if (candidateBytes.Length == entry.ApiKeyBytes.Length &&
                CryptographicOperations.FixedTimeEquals(candidateBytes, entry.ApiKeyBytes))
            {
                matchedAppId = entry.NormalizedAppId;
                matchedEnabled = entry.Enabled;
            }
        }

        if (matchedAppId is null)
        {
            _logger.Warn(profiler.StopLog("[CAPTCHA_AUTH_FAIL] Invalid X-Api-Key provided."));
            return new ApiKeyAuthResult(false, null, false);
        }

        _logger.Trace(profiler.StopLog("AuthenticateApiKey matched appId={AppId}, enabled={Enabled}"), matchedAppId, matchedEnabled);
        return new ApiKeyAuthResult(true, matchedAppId, matchedEnabled);
    }

    public IReadOnlyCollection<string> GetAllowedOrigins()
    {
        var origins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in _appsById.Values)
        {
            if (!app.Enabled)
            {
                continue;
            }

            foreach (var origin in app.AllowedOrigins)
            {
                if (!StringUtil.IsNullOrWhiteSpace(origin))
                {
                    origins.Add(origin.Trim().TrimEnd('/'));
                }
            }
        }

        return origins;
    }

    public IReadOnlyCollection<IPAddress> GetTrustedProxies() => _trustedProxies;

    public RateLimitOptions GetRateLimitOptions() => _options.RateLimit;

    internal static string NormalizeIdentifier(string value) => value.Trim().ToLowerInvariant();
}
