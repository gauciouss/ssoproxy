using gd.Util;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using NLog;
using ssoproxymgr.Models;

namespace ssoproxymgr.Filters;

public sealed class SessionAuthorizeFilter : IAsyncActionFilter
{
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var profiler = new Profiler("ssoproxymgr.Filters.SessionAuthorizeFilter.OnActionExecutionAsync");
        var controllerName = context.RouteData.Values["controller"]?.ToString() ?? string.Empty;
        var actionName = context.RouteData.Values["action"]?.ToString() ?? string.Empty;
        var requestPath = context.HttpContext.Request.Path.Value ?? string.Empty;
        _logger.Trace(profiler.StartLog("params: controller={Controller}, action={Action}, path={Path}"), controllerName, actionName, requestPath);

        try
        {
            var isAccountController = string.Equals(controllerName, "Account", StringComparison.OrdinalIgnoreCase);
            var allowAnonymous = context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any();

            if (isAccountController || allowAnonymous)
            {
                _logger.Info(profiler.StopLog("params: controller={Controller}, action={Action}, path={Path}, result=Bypassed"), controllerName, actionName, requestPath);
                await next();
                return;
            }

            var loginUser = context.HttpContext.Session.GetLoginUser();
            if (loginUser is null || string.IsNullOrWhiteSpace(loginUser.Username))
            {
                if (context.HttpContext.User.Identity?.IsAuthenticated == true)
                {
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                }

                if (context.HttpContext.Request.Path.StartsWithSegments("/api"))
                {
                    var unauthorizedBody = new { message = "登入工作階段已過期，請重新登入。" };
                    _logger.Info(profiler.StopLog("params: controller={Controller}, action={Action}, path={Path}, result=Unauthorized({@Result})"), controllerName, actionName, requestPath, unauthorizedBody);
                    context.Result = new UnauthorizedObjectResult(unauthorizedBody);
                    return;
                }

                var returnUrl = $"{context.HttpContext.Request.Path}{context.HttpContext.Request.QueryString}";
                _logger.Info(profiler.StopLog("params: controller={Controller}, action={Action}, path={Path}, result=RedirectToLogin(returnUrl={ReturnUrl})"), controllerName, actionName, requestPath, returnUrl);
                context.Result = new RedirectToActionResult("Login", "Account", new { returnUrl });
                return;
            }

            _logger.Info(profiler.StopLog("params: controller={Controller}, action={Action}, path={Path}, result=Authorized(username={Username})"), controllerName, actionName, requestPath, loginUser.Username);
            await next();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: controller={Controller}, action={Action}, path={Path}, error={Error}"), controllerName, actionName, requestPath, ex.Message);
            throw;
        }
    }
}
