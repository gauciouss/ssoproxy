using gd.Util;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NLog;
using ssoproxymgr.Models;
using ssoproxymgr.Services;

namespace ssoproxymgr.Controllers;

[Authorize]
[ApiController]
[Route("api/dashboard")]
public class DashboardApiController : ControllerBase
{
    private readonly ReverseProxyManagerService _proxyService;
    private readonly BulletinBoardService _bulletinService;
    private readonly StopIndustryService _stopIndustryService;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public DashboardApiController(
        ReverseProxyManagerService proxyService,
        BulletinBoardService bulletinService,
        StopIndustryService stopIndustryService)
    {
        _proxyService = proxyService;
        _bulletinService = bulletinService;
        _stopIndustryService = stopIndustryService;
    }

    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary()
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.DashboardApiController.GetSummary");
        _logger.Trace(profiler.StartLog("params: (none)"));

        var errors = new List<string>();
        ReverseProxyConfigPayload proxyConfig = new();
        List<BulletinBoardModel> bulletins = new();
        List<BulletinBoardModel> activeBulletins = new();
        List<StopIndustryModel> stopIndustries = new();

        try
        {
            proxyConfig = await _proxyService.LoadCurrentConfigAsync();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), section=ReverseProxy, error={Error}"), ex.Message);
            errors.Add($"Reverse Proxy 設定載入失敗：{ex.Message}");
        }

        try
        {
            bulletins = await _bulletinService.GetAllAsync();
            activeBulletins = await _bulletinService.GetActiveAsync();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), section=BulletinBoard, error={Error}"), ex.Message);
            errors.Add($"公告欄載入失敗：{ex.Message}");
        }

        try
        {
            stopIndustries = await _stopIndustryService.GetAllAsync();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), section=StopIndustry, error={Error}"), ex.Message);
            errors.Add($"站停業種設定載入失敗：{ex.Message}");
        }

        var now = DateTime.Now;
        var activeStopIndustries = stopIndustries
            .Where(x => x.IsConfigured && x.IsEnabled && x.StartTime.HasValue && x.EndTime.HasValue && x.StartTime.Value <= now && x.EndTime.Value >= now)
            .ToList();

        var summary = new
        {
            proxy = new
            {
                clusterCount = proxyConfig.Clusters.Count,
                enabledClusterCount = proxyConfig.Clusters.Count(x => x.IsEnabled),
                destinationCount = proxyConfig.Destinations.Count,
                enabledDestinationCount = proxyConfig.Destinations.Count(x => x.IsEnabled),
                routeCount = proxyConfig.Routes.Count,
                enabledRouteCount = proxyConfig.Routes.Count(x => x.IsEnabled)
            },
            bulletin = new
            {
                totalCount = bulletins.Count,
                activeCount = activeBulletins.Count,
                activeItems = activeBulletins.Take(5).ToList()
            },
            stopIndustry = new
            {
                totalCount = stopIndustries.Count,
                configuredCount = stopIndustries.Count(x => x.IsConfigured),
                activeCount = activeStopIndustries.Count,
                activeItems = activeStopIndustries
            },
            errors
        };

        _logger.Info(profiler.StopLog("params: (none), result={@Result}"), summary);
        return Ok(summary);
    }
}
