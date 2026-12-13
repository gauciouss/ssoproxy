using System.Net;
using captchaservice.Core;

namespace captchaservice.Services;

public sealed record ResolvedAppScene(
    CaptchaAppConfig AppConfig,
    string NormalizedAppId,
    string NormalizedScene);

public sealed record ApiKeyAuthResult(
    bool IsValid,
    string? NormalizedAppId,
    bool IsEnabled);

public interface IAppRegistryService
{
    ResolvedAppScene ResolveAppAndScene(string? appId, string? scene);

    ApiKeyAuthResult AuthenticateApiKey(string? providedApiKey);

    IReadOnlyCollection<string> GetAllowedOrigins();

    IReadOnlyCollection<IPAddress> GetTrustedProxies();

    RateLimitOptions GetRateLimitOptions();
}
