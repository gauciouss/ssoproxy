using gd.Core;
using gd.Util;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using NLog;

namespace ssoproxy.Filters;

/// <summary>
/// 檢查請求來源 IP 是否位於組態 BypassIP 白名單中；若不在白名單內則拒絕存取（HTTP 403）。
/// </summary>
public sealed class BypassIpFilter : IAsyncActionFilter
{
    private readonly IConfiguration _configuration;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public BypassIpFilter(IConfiguration configuration)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
    }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var profiler = new Profiler(nameof(BypassIpFilter));
        var clientIp = HttpUtil.GetClientIp(context.HttpContext);
        var requestPath = context.HttpContext.Request.Path.Value ?? string.Empty;
        var inputParams = new { Method = nameof(OnActionExecutionAsync), ClientIp = clientIp, Path = requestPath };
        _logger.Trace(profiler.StartLog("Checking BypassIP whitelist. Input: {@Input}"), inputParams);

        try
        {
            var bypassIpConfig = _configuration["BypassIP"];
            if (!IsIpAllowed(clientIp, bypassIpConfig))
            {
                profiler.Stop();
                var errorResponse = new ResponseEntity(null, GDExCode.Forbidden, profiler.ExecutionTime);
                _logger.Warn(
                    profiler.StopLog("[MGR_IP_FORBIDDEN] Request IP is not in BypassIP whitelist. Input: {@Input}, Output: 403"),
                    inputParams);

                context.Result = new ObjectResult(errorResponse)
                {
                    StatusCode = StatusCodes.Status403Forbidden
                };
                return;
            }

            _logger.Info(profiler.StopLog("[MGR_IP_ALLOWED] Request IP passed BypassIP whitelist. Input: {@Input}"), inputParams);
            await next();
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("GDException during BypassIP check. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Unexpected error during BypassIP check. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }

    internal static bool IsIpAllowed(string? clientIp, string? bypassIpConfig)
    {
        if (Util.IsEmpty(clientIp) || Util.IsEmpty(bypassIpConfig))
        {
            return false;
        }

        var allowedIps = bypassIpConfig!
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return allowedIps.Any(ip => string.Equals(ip, clientIp, StringComparison.OrdinalIgnoreCase));
    }
}
