using gd.Util;
using NLog;
using StackExchange.Redis;

namespace captchaservice.Repository.Redis;

/// <summary>
/// 建立 Redis Sentinel 連線多工器，支援啟動重試與自動主從故障切換。
/// </summary>
public static class CaptchaRedisConnector
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public static IConnectionMultiplexer Connect(string? connectionString, int maxRetries = 5, int retryDelayMs = 3000)
    {
        if (StringUtil.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Redis 連線字串 ConnectionStrings:Redis 未設定。");
        }

        var retryCount = 0;
        while (true)
        {
            try
            {
                return ConnectionMultiplexer.Connect(connectionString!);
            }
            catch (Exception ex)
            {
                retryCount++;
                Logger.Warn(ex, "[CAPTCHA_REDIS_RETRY] Redis connection failed; retry {RetryCount}/{MaxRetries}.", retryCount, maxRetries);
                if (retryCount >= maxRetries)
                {
                    throw;
                }

                Thread.Sleep(retryDelayMs);
            }
        }
    }
}
