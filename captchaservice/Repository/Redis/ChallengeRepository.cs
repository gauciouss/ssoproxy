using captchaservice.Core;
using gd.Core;
using gd.Util;
using NLog;
using StackExchange.Redis;

namespace captchaservice.Repository.Redis;

public sealed class ChallengeRepository : IChallengeRepository
{
    private readonly IDatabase _database;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public ChallengeRepository(IConnectionMultiplexer connectionMultiplexer)
    {
        ArgumentNullException.ThrowIfNull(connectionMultiplexer);
        _database = connectionMultiplexer.GetDatabase();
    }

    public async Task StoreAnswerHashAsync(string key, string answerHashHex, TimeSpan expiry, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(ChallengeRepository));
        _logger.Trace(profiler.StartLog("StoreAnswerHashAsync key={Key}, ttlSeconds={TtlSeconds}"), key, (int)expiry.TotalSeconds);

        try
        {
            ct.ThrowIfCancellationRequested();
            await _database.StringSetAsync(key, answerHashHex, expiry);
            _logger.Trace(profiler.StopLog("StoreAnswerHashAsync completed key={Key}"), key);
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("[CAPTCHA_REDIS_ERROR] StoreAnswerHashAsync failed key={Key}"), key);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("[CAPTCHA_REDIS_ERROR] Redis write failed key={Key}"), key);
            throw new GDException(CaptchaExCode.RedisUnavailable, ex);
        }
    }

    public async Task<string?> GetAndDeleteAnswerHashAsync(string key, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(ChallengeRepository));
        _logger.Trace(profiler.StartLog("GetAndDeleteAnswerHashAsync key={Key}"), key);

        try
        {
            ct.ThrowIfCancellationRequested();
            var value = await _database.StringGetDeleteAsync(key);
            var exists = !value.IsNull;
            _logger.Trace(profiler.StopLog("GetAndDeleteAnswerHashAsync completed key={Key}, found={Found}"), key, exists);
            return exists ? value.ToString() : null;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("[CAPTCHA_REDIS_ERROR] GetAndDeleteAnswerHashAsync failed key={Key}"), key);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("[CAPTCHA_REDIS_ERROR] Redis GETDEL failed key={Key}"), key);
            throw new GDException(CaptchaExCode.RedisUnavailable, ex);
        }
    }
}
