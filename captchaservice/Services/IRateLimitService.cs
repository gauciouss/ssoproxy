using captchaservice.Core;

namespace captchaservice.Services;

public interface IRateLimitService
{
    /// <summary>
    /// 檢查來源 IP 與目標 AppId 是否皆位於限流配額內，超限時拋出 RateLimitExceededException。
    /// </summary>
    Task EnsureWithinLimitAsync(string clientIp, string normalizedAppId, CaptchaAppConfig appConfig, CancellationToken ct = default);
}
