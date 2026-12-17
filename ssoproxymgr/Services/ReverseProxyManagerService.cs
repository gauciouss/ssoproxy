using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using gd.Core;
using gd.Util;
using NLog;
using ssoproxymgr.Models;
using ssoproxymgr.Repository.Proxy;

namespace ssoproxymgr.Services;

public sealed class ReverseProxyManagerService
{
    public const string InternalHttpClientName = "SsoproxyInternal";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IConfiguration _configuration;
    private readonly IReverseProxyConfigDao _configDao;
    private readonly HttpClient _httpClient;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public ReverseProxyManagerService(IConfiguration configuration, IReverseProxyConfigDao configDao, IHttpClientFactory httpClientFactory, IHttpContextAccessor httpContextAccessor)
    {
        _configuration = configuration;
        _configDao = configDao;
        _httpClient = httpClientFactory.CreateClient(InternalHttpClientName);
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
                    IsEnabled = x.IsEnabled,
                    RequireToken = x.RequireToken,
                    BypassPathPatterns = x.BypassPathPatterns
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
                throw new GDException(GDExCode.InvalidInput, "反向代理設定內容不可為空。");
            }

            ValidateRouteBypassPatterns(payload.Routes);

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
                    route.IsEnabled,
                    route.RequireToken,
                    Util.IsEmpty(route.BypassPathPatterns) ? null : route.BypassPathPatterns!.Trim()));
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

            var targetBaseUrls = ResolvePublishBaseUrls();
            var httpContext = _httpContextAccessor.HttpContext;
            var sessionToken = httpContext?.Session.GetLoginUser()?.SsoproxyAccessToken;
            var proxyToken = !string.IsNullOrWhiteSpace(sessionToken)
                ? sessionToken
                : httpContext?.User?.FindFirst("SsoproxyAccessToken")?.Value;

            var failures = new List<string>();
            foreach (var baseUrl in targetBaseUrls)
            {
                var publishUrl = $"{baseUrl.TrimEnd('/')}/api/Mgr/publish";
                using var request = new HttpRequestMessage(HttpMethod.Post, publishUrl)
                {
                    Content = JsonContent.Create(payload)
                };

                if (!string.IsNullOrWhiteSpace(proxyToken))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", proxyToken);
                }

                HttpResponseMessage response;
                try
                {
                    response = await _httpClient.SendAsync(request);
                }
                catch (Exception sendEx)
                {
                    failures.Add($"{baseUrl}: {sendEx.Message}");
                    continue;
                }

                using (response)
                {
                    var rawBody = await response.Content.ReadAsStringAsync();

                    if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
                    {
                        var location = response.Headers.Location?.ToString() ?? string.Empty;
                        failures.Add($"{baseUrl}: 被重導向（HTTP {(int)response.StatusCode} {location}），請確認 ssoproxy 的 BypassIP 白名單與驗證設定。");
                        continue;
                    }

                    if (!response.IsSuccessStatusCode)
                    {
                        failures.Add($"{baseUrl}: HTTP {(int)response.StatusCode} - {rawBody}");
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(rawBody) || rawBody.TrimStart().StartsWith("<", StringComparison.Ordinal))
                    {
                        failures.Add($"{baseUrl}: 回傳非 JSON 內容（疑似被重導向至登入頁）。");
                        continue;
                    }

                    try
                    {
                        var publishResult = JsonSerializer.Deserialize<PublishApiResponse>(rawBody, JsonOptions);
                        if (publishResult is null || !publishResult.Success)
                        {
                            failures.Add($"{baseUrl}: 發佈回應失敗（{publishResult?.Message ?? rawBody}）。");
                        }
                    }
                    catch (JsonException)
                    {
                        failures.Add($"{baseUrl}: 無法解析發佈回應 JSON。");
                    }
                }
            }

            if (failures.Count > 0)
            {
                throw new InvalidOperationException($"Publish to ssoproxy failed ({failures.Count}/{targetBaseUrls.Count}): {string.Join(" | ", failures)}");
            }

            _logger.Info(profiler.StopLog("params: payload={@Payload}, publishedNodes={NodeCount}, nodes={@Nodes}"), payload, targetBaseUrls.Count, targetBaseUrls);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: payload={@Payload}, error={Error}"), payload, ex.Message);
            throw;
        }
    }

    internal IReadOnlyList<string> ResolvePublishBaseUrls()
    {
        var configuredUrls = _configuration["SsoproxyPublishBaseUrls"];
        if (string.IsNullOrWhiteSpace(configuredUrls))
        {
            configuredUrls = _configuration["SsoproxyApiBaseUrl"];
        }

        if (string.IsNullOrWhiteSpace(configuredUrls))
        {
            return new[] { "http://localhost:5000" };
        }

        var urls = configuredUrls
            .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return urls.Count > 0 ? urls : new[] { "http://localhost:5000" };
    }

    private static void ValidateRouteBypassPatterns(IEnumerable<ReverseProxyRouteModel>? routes)
    {
        if (routes is null)
        {
            return;
        }

        var errors = new List<string>();
        foreach (var route in routes)
        {
            if (Util.IsEmpty(route.BypassPathPatterns))
            {
                continue;
            }

            var lines = route.BypassPathPatterns!.Split(new[] { '\r', '\n' }, StringSplitOptions.None);
            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].Trim();
                if (Util.IsEmpty(trimmed))
                {
                    continue;
                }

                try
                {
                    _ = new Regex(trimmed, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
                }
                catch (ArgumentException ex)
                {
                    errors.Add($"Route「{route.RouteName}」第 {i + 1} 行 Regex 語法錯誤（{trimmed}）：{ex.Message}");
                }
            }
        }

        if (errors.Count > 0)
        {
            throw new GDException(GDExCode.InvalidInput, string.Join("；", errors));
        }
    }

    private sealed class PublishApiResponse
    {
        public bool Success { get; set; }
        public string? Message { get; set; }
    }
}
