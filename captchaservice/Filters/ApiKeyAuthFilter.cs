using captchaservice.Core;
using captchaservice.Services;
using gd.Core;
using gd.Util;
using Microsoft.AspNetCore.Mvc.Filters;
using NLog;

namespace captchaservice.Filters;

/// <summary>
/// 內部驗證端點專屬 API Key 鑑權過濾器，以常數時間驗證 X-Api-Key 並寫入已認證之 AppId。
/// </summary>
public sealed class ApiKeyAuthFilter : IAsyncActionFilter
{
    public const string ApiKeyHeaderName = "X-Api-Key";
    public const string AuthenticatedAppIdItemKey = "Captcha.AuthenticatedAppId";

    private readonly IAppRegistryService _appRegistryService;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public ApiKeyAuthFilter(IAppRegistryService appRegistryService)
    {
        _appRegistryService = appRegistryService ?? throw new ArgumentNullException(nameof(appRegistryService));
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var profiler = new Profiler(nameof(ApiKeyAuthFilter));
        _logger.Trace(profiler.StartLog("Validating internal API key for path={Path}"), context.HttpContext.Request.Path);

        if (!context.HttpContext.Request.Headers.TryGetValue(ApiKeyHeaderName, out var headerValues) ||
            headerValues.Count == 0 ||
            StringUtil.IsNullOrWhiteSpace(headerValues[0]))
        {
            _logger.Warn(profiler.StopLog("[CAPTCHA_AUTH_FAIL] Missing X-Api-Key header on {Path}."), context.HttpContext.Request.Path);
            throw new GDException(CaptchaExCode.MissingOrInvalidApiKey);
        }

        var authResult = _appRegistryService.AuthenticateApiKey(headerValues[0]);
        if (!authResult.IsValid || StringUtil.IsNullOrWhiteSpace(authResult.NormalizedAppId))
        {
            _logger.Warn(profiler.StopLog("[CAPTCHA_AUTH_FAIL] Invalid X-Api-Key on {Path}."), context.HttpContext.Request.Path);
            throw new GDException(CaptchaExCode.MissingOrInvalidApiKey);
        }

        if (!authResult.IsEnabled)
        {
            _logger.Warn(profiler.StopLog("[CAPTCHA_AUTH_FAIL] Disabled appId={AppId} attempted internal access."), authResult.NormalizedAppId);
            throw new GDException(CaptchaExCode.AppIdMismatch);
        }

        context.HttpContext.Items[AuthenticatedAppIdItemKey] = authResult.NormalizedAppId!;
        _logger.Trace(profiler.StopLog("Internal API key authenticated for appId={AppId}."), authResult.NormalizedAppId);

        await next();
    }
}
