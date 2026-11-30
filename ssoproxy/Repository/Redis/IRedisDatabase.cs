namespace ssoproxy.Repository.Redis;

public interface IRedisDatabase
{
    Task<string?> GetStringAsync(string key);

    // 設定字串值，若提供 expiry 將設定過期時間
    Task SetStringAsync(string key, string value, TimeSpan? expiry = null);

    // 刪除鍵值，若刪除成功回傳 true
    Task<bool> RemoveAsync(string key);

    // 原子遞增計數器，若提供 expiry 且尚未設定過期時間則一併設定 TTL
    Task<long> IncrementAsync(string key, TimeSpan? expiry = null);

    // 取得鍵值剩餘存活時間
    Task<TimeSpan?> GetTimeToLiveAsync(string key);

    // 檢查鍵值是否存在
    Task<bool> KeyExistsAsync(string key);

    // 加入 Set 集合，若提供 expiry 且長於現有 TTL 則延長集合過期時間
    Task SetAddAsync(string key, string value, TimeSpan? expiry = null);

    // 自 Set 集合移除成員
    Task<bool> SetRemoveAsync(string key, string value);

    // 取得 Set 集合所有成員
    Task<string[]> SetMembersAsync(string key);

    // 加入或更新 SortedSet 成員與分數
    Task SortedSetAddAsync(string key, string member, double score);

    // 取得 SortedSet 指定成員分數
    Task<double?> SortedSetScoreAsync(string key, string member);

    // 自 SortedSet 移除指定成員
    Task<bool> SortedSetRemoveAsync(string key, string member);

    // 移除 SortedSet 分數區間內的成員
    Task<long> SortedSetRemoveRangeByScoreAsync(string key, double start, double stop);

    // 依分數由大到小取得 SortedSet 成員
    Task<string[]> SortedSetRangeByScoreDescendingAsync(
        string key,
        double minScore = double.NegativeInfinity,
        double maxScore = double.PositiveInfinity);

    // 取得 SortedSet 成員總數（ZCARD）
    Task<long> SortedSetLengthAsync(string key);

    // 依排名由分數高到低分頁取得 SortedSet 成員（ZREVRANGE）
    Task<string[]> SortedSetRangeByRankDescendingAsync(string key, long start = 0, long stop = -1);
}
