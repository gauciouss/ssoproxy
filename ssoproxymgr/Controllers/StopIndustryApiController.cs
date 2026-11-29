using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ssoproxymgr.Models;
using ssoproxymgr.Services;

namespace ssoproxymgr.Controllers;

[Authorize]
[ApiController]
[Route("api/stop-industry")]
public class StopIndustryApiController : ControllerBase
{
    private readonly StopIndustryService _service;

    public StopIndustryApiController(StopIndustryService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<ActionResult<List<StopIndustryModel>>> GetAll()
    {
        return Ok(await _service.GetAllAsync());
    }

    [HttpPost]
    public async Task<ActionResult<StopIndustryModel>> Save([FromBody] StopIndustryUpsertRequest request)
    {
        try
        {
            var saved = await _service.SaveAsync(request);
            return Ok(saved);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("{industryId}")]
    public async Task<ActionResult<StopIndustryModel>> Update(string industryId, [FromBody] StopIndustryUpsertRequest request)
    {
        try
        {
            request.IndustryId = industryId;
            var saved = await _service.SaveAsync(request);
            return Ok(saved);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpDelete("{industryId}")]
    public async Task<IActionResult> Delete(string industryId)
    {
        var deleted = await _service.DeleteAsync(industryId);
        if (!deleted)
        {
            return NotFound(new { message = $"找不到業種代碼「{industryId}」。" });
        }

        return Ok(new { success = true, message = "站停業種設定已刪除。" });
    }
}
