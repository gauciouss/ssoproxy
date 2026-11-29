using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ssoproxymgr.Controllers;

[Authorize]
public class StopIndustryController : Controller
{
    public IActionResult Index()
    {
        return View();
    }
}
