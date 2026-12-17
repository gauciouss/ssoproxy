using gd.Core;
using gd.Util;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NLog;
using ssoproxymgr.Models;
using ssoproxymgr.Services;

namespace ssoproxymgr.Controllers;

[Authorize]
[ApiController]
[Route("api/proxy")]
public class ProxyManagerApiController : ControllerBase
{
    private readonly ReverseProxyManagerService _service;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public ProxyManagerApiController(ReverseProxyManagerService service)
    {
        _service = service;
    }

    [HttpGet("config")]
    public async Task<ActionResult<ReverseProxyConfigPayload>> GetConfig()
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.ProxyManagerApiController.GetConfig");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var config = await _service.LoadCurrentConfigAsync();
            _logger.Info(profiler.StopLog("params: (none), result={@Result}"), config);
            return Ok(config);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), error={Error}"), ex.Message);
            throw;
        }
    }

    [HttpPost("save")]
    public async Task<IActionResult> Save([FromBody] ReverseProxyConfigPayload payload)
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.ProxyManagerApiController.Save");
        _logger.Trace(profiler.StartLog("params: payload={@Payload}"), payload);

        try
        {
            await _service.SaveConfigAsync(payload ?? new ReverseProxyConfigPayload());
            var result = new { success = true, message = "Saved to SQL." };
            _logger.Info(profiler.StopLog("params: payload={@Payload}, result={@Result}"), payload, result);
            return Ok(result);
        }
        catch (GDException ex) when (string.Equals(ex.ErrorCode, GDExCode.InvalidInput.Code, StringComparison.Ordinal))
        {
            _logger.Warn(ex, profiler.StopLog("params: payload={@Payload}, validationError={Error}"), payload, ex.Message);
            return BadRequest(new { success = false, message = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: payload={@Payload}, error={Error}"), payload, ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError, new { success = false, message = $"儲存到資料庫失敗：{ex.Message}" });
        }
    }

    [HttpPost("publish")]
    public async Task<IActionResult> Publish([FromBody] ReverseProxyConfigPayload payload)
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.ProxyManagerApiController.Publish");
        _logger.Trace(profiler.StartLog("params: payload={@Payload}"), payload);

        try
        {
            await _service.PublishAsync(payload ?? new ReverseProxyConfigPayload());
            var result = new { success = true, message = "Published to reverse proxy." };
            _logger.Info(profiler.StopLog("params: payload={@Payload}, result={@Result}"), payload, result);
            return Ok(result);
        }
        catch (GDException ex) when (string.Equals(ex.ErrorCode, GDExCode.InvalidInput.Code, StringComparison.Ordinal))
        {
            _logger.Warn(ex, profiler.StopLog("params: payload={@Payload}, validationError={Error}"), payload, ex.Message);
            return BadRequest(new { success = false, message = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: payload={@Payload}, error={Error}"), payload, ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError, new { success = false, message = $"發佈到 ssoproxy 失敗：{ex.Message}" });
        }
    }
}
