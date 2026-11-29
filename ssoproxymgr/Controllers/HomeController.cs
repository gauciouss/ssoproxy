using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ssoproxymgr.Controllers;

[Authorize]
public class HomeController : Controller
{
    [HttpGet("/")]
    [HttpGet("/index")]
    public IActionResult Index()
    {
        return View("~/Views/Index.cshtml");
    }
}
