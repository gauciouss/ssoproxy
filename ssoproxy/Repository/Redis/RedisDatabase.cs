using StackExchange.Redis;

namespace ssoproxy.Repository.Redis;

public class RedisDatabase : IRedisDatabase
{
    private readonly IDatabase _db;

    public RedisDatabase(IConnectionMultiplexer connectionMultiplexer)
    {
        _db = connectionMultiplexer.GetDatabase();
    }

    public async Task<string?> GetStringAsync(string key)
    {
        return await _db.StringGetAsync(key);
    }

    public async Task<string?> GetDeleteStringAsync(string key)
    {
        var value = await _db.StringGetDeleteAsync(key);
        return value.IsNull ? null : value.ToString();
    }

    public async Task SetStringAsync(string key, string value, TimeSpan? expiry = null)
    {
        if (expiry.HasValue)
        {
            await _db.StringSetAsync(key, value, expiry.Value);
        }
        else
        {
            await _db.StringSetAsync(key, value);
        }
    }

    public async Task<bool> RemoveAsync(string key)
    {
        return await _db.KeyDeleteAsync(key);
    }

    public async Task<TimeSpan?> GetTimeToLiveAsync(string key)
    {
        return await _db.KeyTimeToLiveAsync(key);
    }

    public async Task<bool> KeyExpireAsync(string key, TimeSpan expiry)
    {
        return await _db.KeyExpireAsync(key, expiry);
    }

    public async Task<bool> KeyExistsAsync(string key)
    {
        return await _db.KeyExistsAsync(key);
    }

    public async Task SetAddAsync(string key, string value, TimeSpan? expiry = null)
    {
        await _db.SetAddAsync(key, value);

        if (expiry.HasValue)
        {
            var currentTtl = await _db.KeyTimeToLiveAsync(key);
            if (!currentTtl.HasValue || expiry.Value > currentTtl.Value)
            {
                await _db.KeyExpireAsync(key, expiry.Value);
            }
        }
    }

    public async Task<bool> SetRemoveAsync(string key, string value)
    {
        return await _db.SetRemoveAsync(key, value);
    }

    public async Task<string[]> SetMembersAsync(string key)
    {
        var values = await _db.SetMembersAsync(key);
        return values
            .Where(v => !v.IsNullOrEmpty)
            .Select(v => v.ToString())
            .ToArray();
    }

    public async Task SortedSetAddAsync(string key, string member, double score)
    {
        await _db.SortedSetAddAsync(key, member, score);
    }

    public async Task<double?> SortedSetScoreAsync(string key, string member)
    {
        return await _db.SortedSetScoreAsync(key, member);
    }

    public async Task<bool> SortedSetRemoveAsync(string key, string member)
    {
        return await _db.SortedSetRemoveAsync(key, member);
    }

    public async Task<long> SortedSetRemoveRangeByScoreAsync(string key, double start, double stop)
    {
        return await _db.SortedSetRemoveRangeByScoreAsync(key, start, stop);
    }

    public async Task<string[]> SortedSetRangeByScoreDescendingAsync(
        string key,
        double minScore = double.NegativeInfinity,
        double maxScore = double.PositiveInfinity)
    {
        var values = await _db.SortedSetRangeByScoreAsync(
            key,
            start: minScore,
            stop: maxScore,
            exclude: Exclude.None,
            order: Order.Descending);

        return values
            .Where(v => !v.IsNullOrEmpty)
            .Select(v => v.ToString())
            .ToArray();
    }
}
