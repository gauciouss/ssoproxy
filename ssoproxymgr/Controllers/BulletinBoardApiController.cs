using gd.Util;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NLog;
using ssoproxymgr.Models;
using ssoproxymgr.Services;

namespace ssoproxymgr.Controllers;

[Authorize]
[ApiController]
[Route("api/bulletin")]
public class BulletinBoardApiController : ControllerBase
{
    private readonly BulletinBoardService _service;
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public BulletinBoardApiController(BulletinBoardService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<ActionResult<List<BulletinBoardModel>>> GetAll()
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.BulletinBoardApiController.GetAll");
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

    [HttpGet("active")]
    public async Task<ActionResult<List<BulletinBoardModel>>> GetActive()
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.BulletinBoardApiController.GetActive");
        _logger.Trace(profiler.StartLog("params: (none)"));

        try
        {
            var result = await _service.GetActiveAsync();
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
    public async Task<ActionResult<BulletinBoardModel>> Create([FromBody] BulletinBoardUpsertRequest request)
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.BulletinBoardApiController.Create");
        _logger.Trace(profiler.StartLog("params: request={@Request}"), request);

        try
        {
            var created = await _service.CreateAsync(request);
            _logger.Info(profiler.StopLog("params: request={@Request}, result={@Result}"), request, created);
            return Ok(created);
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

    [HttpPut("{serialNo:int}")]
    public async Task<ActionResult<BulletinBoardModel>> Update(int serialNo, [FromBody] BulletinBoardUpsertRequest request)
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.BulletinBoardApiController.Update");
        _logger.Trace(profiler.StartLog("params: serialNo={SerialNo}, request={@Request}"), serialNo, request);

        try
        {
            var updated = await _service.UpdateAsync(serialNo, request);
            if (updated is null)
            {
                var notFoundBody = new { message = $"找不到編號 {serialNo} 的公告。" };
                _logger.Info(profiler.StopLog("params: serialNo={SerialNo}, request={@Request}, result=NotFound({@Result})"), serialNo, request, notFoundBody);
                return NotFound(notFoundBody);
            }

            _logger.Info(profiler.StopLog("params: serialNo={SerialNo}, request={@Request}, result={@Result}"), serialNo, request, updated);
            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            _logger.Error(ex, profiler.StopLog("params: serialNo={SerialNo}, request={@Request}, error={Error}"), serialNo, request, ex.Message);
            var errorBody = new { message = ex.Message };
            _logger.Info(profiler.StopLog("params: serialNo={SerialNo}, request={@Request}, result=BadRequest({@Result})"), serialNo, request, errorBody);
            return BadRequest(errorBody);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: serialNo={SerialNo}, request={@Request}, error={Error}"), serialNo, request, ex.Message);
            throw;
        }
    }

    [HttpDelete("{serialNo:int}")]
    public async Task<IActionResult> Delete(int serialNo)
    {
        var profiler = new Profiler("ssoproxymgr.Controllers.BulletinBoardApiController.Delete");
        _logger.Trace(profiler.StartLog("params: serialNo={SerialNo}"), serialNo);

        try
        {
            var deleted = await _service.DeleteAsync(serialNo);
            if (!deleted)
            {
                var notFoundBody = new { message = $"找不到編號 {serialNo} 的公告。" };
                _logger.Info(profiler.StopLog("params: serialNo={SerialNo}, result=NotFound({@Result})"), serialNo, notFoundBody);
                return NotFound(notFoundBody);
            }

            var okBody = new { success = true, message = "公告已刪除。" };
            _logger.Info(profiler.StopLog("params: serialNo={SerialNo}, result={@Result}"), serialNo, okBody);
            return Ok(okBody);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: serialNo={SerialNo}, error={Error}"), serialNo, ex.Message);
            throw;
        }
    }
}
