using captchaservice.Core;
using captchaservice.Repository.Redis;
using gd.Core;
using gd.Util;
using NLog;

namespace captchaservice.Services;

public sealed class RateLimitService : IRateLimitService
{
    public const string IpRateLimitPrefix = "captcha:rl:ip:";
    public const string AppRateLimitPrefix = "captcha:rl:app:";

    private readonly IRateLimitRepository _rateLimitRepository;
    private readonly IAppRegistryService _appRegistryService;
    private readonly TimeProvider _timeProvider;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public RateLimitService(
        IRateLimitRepository rateLimitRepository,
        IAppRegistryService appRegistryService,
        TimeProvider? timeProvider = null)
    {
        _rateLimitRepository = rateLimitRepository ?? throw new ArgumentNullException(nameof(rateLimitRepository));
        _appRegistryService = appRegistryService ?? throw new ArgumentNullException(nameof(appRegistryService));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task EnsureWithinLimitAsync(
        string clientIp,
        string normalizedAppId,
        CaptchaAppConfig appConfig,
        CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(RateLimitService));
        var safeIp = StringUtil.IsNullOrWhiteSpace(clientIp) ? "unknown" : clientIp.Trim();
        _logger.Trace(profiler.StartLog("EnsureWithinLimitAsync clientIp={ClientIp}, appId={AppId}"), safeIp, normalizedAppId);

        try
        {
            var rateLimitOptions = _appRegistryService.GetRateLimitOptions();
            var windowSeconds = Math.Clamp(rateLimitOptions.WindowSeconds, 10, 3600);
            var ipLimit = Math.Max(1, rateLimitOptions.IpLimitPerWindow);
            var appLimit = Math.Max(1, appConfig.AppLimitPerWindow);

            var windowBucket = _timeProvider.GetUtcNow().ToUnixTimeSeconds() / windowSeconds;

            var ipKey = $"{IpRateLimitPrefix}{safeIp}:{windowBucket}";
            var ipCheck = await _rateLimitRepository.IncrementAsync(ipKey, windowSeconds, ct);
            if (ipCheck.CurrentCount > ipLimit)
            {
                _logger.Warn(
                    profiler.StopLog("[CAPTCHA_RATE_LIMITED] IP rate limit exceeded. clientIp={ClientIp}, count={Count}, limit={Limit}, retryAfter={RetryAfter}s"),
                    safeIp,
                    ipCheck.CurrentCount,
                    ipLimit,
                    ipCheck.RetryAfterSeconds);
                throw new RateLimitExceededException(ipCheck.RetryAfterSeconds);
            }

            var appKey = $"{AppRateLimitPrefix}{normalizedAppId}:{windowBucket}";
            var appCheck = await _rateLimitRepository.IncrementAsync(appKey, windowSeconds, ct);
            if (appCheck.CurrentCount > appLimit)
            {
                _logger.Warn(
                    profiler.StopLog("[CAPTCHA_RATE_LIMITED] App rate limit exceeded. appId={AppId}, count={Count}, limit={Limit}, retryAfter={RetryAfter}s"),
                    normalizedAppId,
                    appCheck.CurrentCount,
                    appLimit,
                    appCheck.RetryAfterSeconds);
                throw new RateLimitExceededException(appCheck.RetryAfterSeconds);
            }

            _logger.Trace(
                profiler.StopLog("EnsureWithinLimitAsync passed. clientIp={ClientIp} ({IpCount}/{IpLimit}), appId={AppId} ({AppCount}/{AppLimit})"),
                safeIp,
                ipCheck.CurrentCount,
                ipLimit,
                normalizedAppId,
                appCheck.CurrentCount,
                appLimit);
        }
        catch (GDException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("[CAPTCHA_REDIS_ERROR] Unexpected error during rate limit check. clientIp={ClientIp}, appId={AppId}"), safeIp, normalizedAppId);
            throw new GDException(CaptchaExCode.RedisUnavailable, ex);
        }
    }
}
