using gd.Core;

namespace captchaservice.Core;

/// <summary>
/// 觸發應用層限流時拋出的專屬 GDException，附帶建議重試秒數供 HTTP Retry-After 標頭使用。
/// </summary>
public sealed class RateLimitExceededException : GDException
{
    public int RetryAfterSeconds { get; }

    public RateLimitExceededException(int retryAfterSeconds)
        : base(CaptchaExCode.RateLimitExceeded)
    {
        RetryAfterSeconds = Math.Max(1, retryAfterSeconds);
    }
}
