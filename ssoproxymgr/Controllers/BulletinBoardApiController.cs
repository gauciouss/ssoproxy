using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ssoproxymgr.Models;
using ssoproxymgr.Services;

namespace ssoproxymgr.Controllers;

[Authorize]
[ApiController]
[Route("api/bulletin")]
public class BulletinBoardApiController : ControllerBase
{
    private readonly BulletinBoardService _service;

    public BulletinBoardApiController(BulletinBoardService service)
    {
        _service = service;
    }

    [HttpGet]
    public async Task<ActionResult<List<BulletinBoardModel>>> GetAll()
    {
        return Ok(await _service.GetAllAsync());
    }

    [HttpGet("active")]
    public async Task<ActionResult<List<BulletinBoardModel>>> GetActive()
    {
        return Ok(await _service.GetActiveAsync());
    }

    [HttpPost]
    public async Task<ActionResult<BulletinBoardModel>> Create([FromBody] BulletinBoardUpsertRequest request)
    {
        try
        {
            var created = await _service.CreateAsync(request);
            return Ok(created);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPut("{serialNo:int}")]
    public async Task<ActionResult<BulletinBoardModel>> Update(int serialNo, [FromBody] BulletinBoardUpsertRequest request)
    {
        try
        {
            var updated = await _service.UpdateAsync(serialNo, request);
            if (updated is null)
            {
                return NotFound(new { message = $"找不到編號 {serialNo} 的公告。" });
            }

            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpDelete("{serialNo:int}")]
    public async Task<IActionResult> Delete(int serialNo)
    {
        var deleted = await _service.DeleteAsync(serialNo);
        if (!deleted)
        {
            return NotFound(new { message = $"找不到編號 {serialNo} 的公告。" });
        }

        return Ok(new { success = true, message = "公告已刪除。" });
    }
}
