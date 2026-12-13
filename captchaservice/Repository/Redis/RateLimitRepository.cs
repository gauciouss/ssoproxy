using captchaservice.Core;
using captchaservice.Models;
using gd.Core;
using gd.Util;
using NLog;
using StackExchange.Redis;

namespace captchaservice.Repository.Redis;

public sealed class RateLimitRepository : IRateLimitRepository
{
    private const string AtomicIncrementLuaScript =
        "local current = redis.call('INCR', KEYS[1])\n" +
        "if current == 1 then\n" +
        "    redis.call('EXPIRE', KEYS[1], tonumber(ARGV[1]))\n" +
        "end\n" +
        "local ttl = redis.call('TTL', KEYS[1])\n" +
        "return { current, ttl }";

    private readonly IDatabase _database;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public RateLimitRepository(IConnectionMultiplexer connectionMultiplexer)
    {
        ArgumentNullException.ThrowIfNull(connectionMultiplexer);
        _database = connectionMultiplexer.GetDatabase();
    }

    public async Task<RateLimitCheckResult> IncrementAsync(string key, int windowSeconds, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(RateLimitRepository));
        _logger.Trace(profiler.StartLog("IncrementAsync key={Key}, windowSeconds={WindowSeconds}"), key, windowSeconds);

        try
        {
            ct.ThrowIfCancellationRequested();
            var result = await _database.ScriptEvaluateAsync(
                AtomicIncrementLuaScript,
                [(RedisKey)key],
                [(RedisValue)windowSeconds]);

            var array = (RedisResult[]?)result;
            if (array is null || array.Length < 2)
            {
                throw new GDException(CaptchaExCode.RedisUnavailable, "Unexpected Redis Lua script result for rate limiting.");
            }

            var currentCount = (long)array[0];
            var ttlSeconds = (int)(long)array[1];
            var retryAfter = ttlSeconds > 0 ? ttlSeconds : Math.Max(1, windowSeconds);
            var checkResult = new RateLimitCheckResult(currentCount, retryAfter);

            _logger.Trace(profiler.StopLog("IncrementAsync completed key={Key}, count={Count}, retryAfter={RetryAfter}"), key, currentCount, retryAfter);
            return checkResult;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("[CAPTCHA_REDIS_ERROR] RateLimit IncrementAsync failed key={Key}"), key);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("[CAPTCHA_REDIS_ERROR] Redis rate limit script failed key={Key}"), key);
            throw new GDException(CaptchaExCode.RedisUnavailable, ex);
        }
    }
}
