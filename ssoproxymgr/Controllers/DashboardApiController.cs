using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
            errors.Add($"Reverse Proxy 設定載入失敗：{ex.Message}");
        }

        try
        {
            bulletins = await _bulletinService.GetAllAsync();
            activeBulletins = await _bulletinService.GetActiveAsync();
        }
        catch (Exception ex)
        {
            errors.Add($"公告欄載入失敗：{ex.Message}");
        }

        try
        {
            stopIndustries = await _stopIndustryService.GetAllAsync();
        }
        catch (Exception ex)
        {
            errors.Add($"站停業種設定載入失敗：{ex.Message}");
        }

        var now = DateTime.Now;
        var activeStopIndustries = stopIndustries
            .Where(x => x.IsEnabled && x.StartTime <= now && x.EndTime >= now)
            .ToList();

        return Ok(new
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
                activeCount = activeStopIndustries.Count,
                activeItems = activeStopIndustries
            },
            errors
        });
    }
}
