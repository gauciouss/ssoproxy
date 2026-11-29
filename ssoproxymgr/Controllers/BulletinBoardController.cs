using gd.Util;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NLog;

namespace ssoproxymgr.Controllers;

[Authorize]
public class BulletinBoardController : Controller
{
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public IActionResult Index()
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.BulletinBoardController.Index");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var result = View();
            _logger.Info(profiler.StopLog("params: (none), result=View(BulletinBoard/Index)"));
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), error={Error}"), ex.Message);
            throw;
        }
    }
}
