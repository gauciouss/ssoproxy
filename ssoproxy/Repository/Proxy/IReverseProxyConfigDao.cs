namespace ssoproxy.Repository.Proxy;

public interface IReverseProxyConfigDao
{
    Task<List<ReverseProxyClusterRecord>> GetClustersAsync(bool includeDisabled = false);
    Task<ReverseProxyClusterRecord?> GetClusterAsync(string clusterId, bool includeDisabled = false);
    Task<int> SaveClusterAsync(ReverseProxyClusterRecord cluster);
    Task<int> DeleteClusterAsync(string clusterId);

    Task<List<ReverseProxyRouteRecord>> GetRoutesAsync(bool includeDisabled = false);
    Task<ReverseProxyRouteRecord?> GetRouteAsync(string routeName, bool includeDisabled = false);
    Task<int> SaveRouteAsync(ReverseProxyRouteRecord route);
    Task<int> DeleteRouteAsync(string routeName);

    Task<List<ReverseProxyDestinationRecord>> GetDestinationsAsync(string? clusterId = null, bool includeDisabled = false);
    Task<ReverseProxyDestinationRecord?> GetDestinationAsync(string clusterId, string destinationName, bool includeDisabled = false);
    Task<int> SaveDestinationAsync(ReverseProxyDestinationRecord destination);
    Task<int> DeleteDestinationAsync(string clusterId, string destinationName);

    /// <summary>
    /// 在單一資料庫交易中原子性儲存 Clusters、Destinations 與 Routes，避免中途失敗造成組態殘缺。
    /// </summary>
    Task PublishConfigAtomicallyAsync(
        IEnumerable<ReverseProxyClusterRecord> clusters,
        IEnumerable<ReverseProxyDestinationRecord> destinations,
        IEnumerable<ReverseProxyRouteRecord> routes,
        CancellationToken ct = default);
}
