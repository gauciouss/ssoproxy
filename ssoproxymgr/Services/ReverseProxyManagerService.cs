using System.Net.Http.Headers;
using System.Net.Http.Json;
using gd.Util;
using NLog;
using ssoproxymgr.Models;
using ssoproxymgr.Repository.Proxy;

namespace ssoproxymgr.Services;

public sealed class ReverseProxyManagerService
{
    private readonly IConfiguration _configuration;
    private readonly IReverseProxyConfigDao _configDao;
    private readonly HttpClient _httpClient;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public ReverseProxyManagerService(IConfiguration configuration, IReverseProxyConfigDao configDao, IHttpClientFactory httpClientFactory, IHttpContextAccessor httpContextAccessor)
    {
        _configuration = configuration;
        _configDao = configDao;
        _httpClient = httpClientFactory.CreateClient();
        _httpContextAccessor = httpContextAccessor;
    }

    public async Task<ReverseProxyConfigPayload> LoadCurrentConfigAsync()
    {
        var profiler = new Profiler("ssoproxymgr.Services.ReverseProxyManagerService.LoadCurrentConfigAsync");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var payload = new ReverseProxyConfigPayload();

            payload.Clusters = (await _configDao.GetClustersAsync(true))
                .Select(x => new ReverseProxyClusterModel
                {
                    ClusterId = x.ClusterId,
                    ClusterName = x.ClusterName,
                    IsEnabled = x.IsEnabled
                })
                .ToList();

            payload.Routes = (await _configDao.GetRoutesAsync(true))
                .Select(x => new ReverseProxyRouteModel
                {
                    RouteName = x.RouteName,
                    ClusterId = x.ClusterId,
                    Order = x.Order,
                    MatchPath = x.MatchPath,
                    MatchHosts = x.MatchHosts,
                    IsEnabled = x.IsEnabled
                })
                .ToList();

            payload.Destinations = (await _configDao.GetDestinationsAsync(includeDisabled: true))
                .Select(x => new ReverseProxyDestinationModel
                {
                    ClusterId = x.ClusterId,
                    DestinationName = x.DestinationName,
                    Address = x.Address,
                    IsEnabled = x.IsEnabled
                })
                .ToList();

            _logger.Info(profiler.StopLog("params: (none), result={@Result}"), payload);
            return payload;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), error={Error}"), ex.Message);
            throw;
        }
    }

    public async Task SaveConfigAsync(ReverseProxyConfigPayload payload)
    {
        var profiler = new Profiler("ssoproxymgr.Services.ReverseProxyManagerService.SaveConfigAsync");
        _logger.Trace(profiler.StartLog("params: payload={@Payload}"), payload);

        try
        {
            if (payload is null)
            {
                throw new ArgumentNullException(nameof(payload));
            }

            foreach (var cluster in payload.Clusters)
            {
                await _configDao.SaveClusterAsync(new ReverseProxyClusterRecord(
                    cluster.ClusterId,
                    cluster.ClusterName,
                    cluster.IsEnabled));
            }

            foreach (var destination in payload.Destinations)
            {
                await _configDao.SaveDestinationAsync(new ReverseProxyDestinationRecord(
                    destination.ClusterId,
                    destination.DestinationName,
                    destination.Address,
                    destination.IsEnabled));
            }

            foreach (var route in payload.Routes)
            {
                await _configDao.SaveRouteAsync(new ReverseProxyRouteRecord(
                    route.RouteName,
                    route.ClusterId,
                    route.Order,
                    route.MatchPath,
                    route.MatchHosts,
                    route.IsEnabled));
            }

            _logger.Info(profiler.StopLog("params: payload={@Payload}, result=void"), payload);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: payload={@Payload}, error={Error}"), payload, ex.Message);
            throw;
        }
    }

    public async Task PublishAsync(ReverseProxyConfigPayload payload)
    {
        var profiler = new Profiler("ssoproxymgr.Services.ReverseProxyManagerService.PublishAsync");
        _logger.Trace(profiler.StartLog("params: payload={@Payload}"), payload);

        try
        {
            await SaveConfigAsync(payload);

            var ssoproxyApiUrl = _configuration["SsoproxyApiBaseUrl"] ?? "http://localhost:5000";
            var httpContext = _httpContextAccessor.HttpContext;
            var sessionToken = httpContext?.Session.GetLoginUser()?.SsoproxyAccessToken;
            var proxyToken = !string.IsNullOrWhiteSpace(sessionToken)
                ? sessionToken
                : httpContext?.User?.FindFirst("SsoproxyAccessToken")?.Value;

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{ssoproxyApiUrl.TrimEnd('/')}/api/Mgr/publish")
            {
                Content = JsonContent.Create(payload)
            };

            if (!string.IsNullOrWhiteSpace(proxyToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", proxyToken);
            }

            var response = await _httpClient.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                var message = await response.Content.ReadAsStringAsync();
                throw new InvalidOperationException($"Publish to ssoproxy failed: {response.StatusCode} - {message}");
            }

            _logger.Info(profiler.StopLog("params: payload={@Payload}, result=StatusCode({StatusCode})"), payload, (int)response.StatusCode);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: payload={@Payload}, error={Error}"), payload, ex.Message);
            throw;
        }
    }
}
