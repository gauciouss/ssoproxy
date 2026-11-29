using gd.Util;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NLog;

namespace ssoproxymgr.Controllers;

[Authorize]
public class HomeController : Controller
{
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    [HttpGet("/")]
    [HttpGet("/index")]
    public IActionResult Index()
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.HomeController.Index");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var result = View("~/Views/Index.cshtml");
            _logger.Info(profiler.StopLog("params: (none), result=View(~/Views/Index.cshtml)"));
            return result;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), error={Error}"), ex.Message);
            throw;
        }
    }
}
