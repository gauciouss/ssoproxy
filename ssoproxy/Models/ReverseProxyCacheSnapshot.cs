using ssoproxy.Repository.Proxy;

namespace ssoproxy.Models;

/// <summary>
/// 儲存在 Redis 中的 YARP 反向代理設定快照。
/// </summary>
public sealed class ReverseProxyCacheSnapshot
{
    public List<ReverseProxyRouteRecord> Routes { get; set; } = new();

    public List<ReverseProxyDestinationRecord> Destinations { get; set; } = new();

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
