using gd.Util;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NLog;
using ssoproxymgr.Models;
using ssoproxymgr.Services;

namespace ssoproxymgr.Controllers;

[Authorize]
[ApiController]
[Route("api/stop-industry")]
public class StopIndustryApiController : ControllerBase
{
    private readonly StopIndustryService _service;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public StopIndustryApiController(StopIndustryService service)
    {
        _service = service;
    }

    [HttpGet("options")]
    public async Task<ActionResult<List<IndustryOptionModel>>> GetOptions()
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.StopIndustryApiController.GetOptions");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var result = await _service.GetIndustryOptionsAsync();
            _logger.Info(profiler.StopLog("params: (none), result={@Result}"), result);
            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), error={Error}"), ex.Message);
            throw;
        }
    }

    [HttpGet]
    public async Task<ActionResult<List<StopIndustryModel>>> GetAll()
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.StopIndustryApiController.GetAll");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var result = await _service.GetAllAsync();
            _logger.Info(profiler.StopLog("params: (none), result={@Result}"), result);
            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: (none), error={Error}"), ex.Message);
            throw;
        }
    }

    [HttpPost]
    public async Task<ActionResult<StopIndustryModel>> Save([FromBody] StopIndustryUpsertRequest request)
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.StopIndustryApiController.Save");
        _logger.Trace(profiler.StartLog("params: request={@Request}"), request);

        try
        {
            var saved = await _service.SaveAsync(request);
            _logger.Info(profiler.StopLog("params: request={@Request}, result={@Result}"), request, saved);
            return Ok(saved);
        }
        catch (ArgumentException ex)
        {
            _logger.Error(ex, profiler.StopLog("params: request={@Request}, error={Error}"), request, ex.Message);
            var errorBody = new { message = ex.Message };
            _logger.Info(profiler.StopLog("params: request={@Request}, result=BadRequest({@Result})"), request, errorBody);
            return BadRequest(errorBody);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: request={@Request}, error={Error}"), request, ex.Message);
            throw;
        }
    }

    [HttpPut("{industryId}")]
    public async Task<ActionResult<StopIndustryModel>> Update(string industryId, [FromBody] StopIndustryUpsertRequest request)
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.StopIndustryApiController.Update");
        _logger.Trace(profiler.StartLog("params: industryId={IndustryId}, request={@Request}"), industryId, request);

        try
        {
            request.IndustryId = industryId;
            var saved = await _service.SaveAsync(request);
            _logger.Info(profiler.StopLog("params: industryId={IndustryId}, request={@Request}, result={@Result}"), industryId, request, saved);
            return Ok(saved);
        }
        catch (ArgumentException ex)
        {
            _logger.Error(ex, profiler.StopLog("params: industryId={IndustryId}, request={@Request}, error={Error}"), industryId, request, ex.Message);
            var errorBody = new { message = ex.Message };
            _logger.Info(profiler.StopLog("params: industryId={IndustryId}, request={@Request}, result=BadRequest({@Result})"), industryId, request, errorBody);
            return BadRequest(errorBody);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: industryId={IndustryId}, request={@Request}, error={Error}"), industryId, request, ex.Message);
            throw;
        }
    }

    [HttpDelete("{industryId}")]
    public async Task<IActionResult> Delete(string industryId)
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.StopIndustryApiController.Delete");
        _logger.Trace(profiler.StartLog("params: industryId={IndustryId}"), industryId);

        try
        {
            var deleted = await _service.DeleteAsync(industryId);
            if (!deleted)
            {
                var notFoundBody = new { message = $"找不到業種代碼「{industryId}」。" };
                _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result=NotFound({@Result})"), industryId, notFoundBody);
                return NotFound(notFoundBody);
            }

            var okBody = new { success = true, message = "站停業種設定已刪除。" };
            _logger.Info(profiler.StopLog("params: industryId={IndustryId}, result={@Result}"), industryId, okBody);
            return Ok(okBody);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: industryId={IndustryId}, error={Error}"), industryId, ex.Message);
            throw;
        }
    }
}
