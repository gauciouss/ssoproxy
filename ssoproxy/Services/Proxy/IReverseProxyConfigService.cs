using ssoproxy.Repository.Proxy;

namespace ssoproxy.Services.Proxy;

/// <summary>
/// 負責管理 YARP 反向代理設定的初始化、DB 載入與 Redis 快取同步。
/// </summary>
public interface IReverseProxyConfigService
{
    /// <summary>
    /// 從資料庫讀取啟用中的 YARP 路由與目的地設定，寫入 Redis 快取並更新記憶體中的 YARP 設定。
    /// 若資料庫讀取失敗，會嘗試從 Redis 快取回退載入。
    /// </summary>
    /// <param name="ct">取消權杖</param>
    /// <returns>成功載入並套用的執行期反向代理設定；若查無有效設定則回傳 null。</returns>
    Task<ReverseProxyRuntimeConfig?> InitializeFromDatabaseAsync(CancellationToken ct = default);
}
