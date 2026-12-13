using captchaservice.Models;

namespace captchaservice.Repository.Redis;

public interface IRateLimitRepository
{
    /// <summary>
    /// 以原子 Lua 腳本遞增固定視窗計數並回傳目前計數與剩餘有效秒數。
    /// </summary>
    Task<RateLimitCheckResult> IncrementAsync(string key, int windowSeconds, CancellationToken ct = default);
}
