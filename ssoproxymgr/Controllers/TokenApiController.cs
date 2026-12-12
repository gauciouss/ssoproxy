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
[Route("api/tokens")]
public class TokenApiController : ControllerBase
{
    private readonly ITokenManagerService _tokenManagerService;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public TokenApiController(ITokenManagerService tokenManagerService)
    {
        _tokenManagerService = tokenManagerService;
    }

    [HttpGet]
    public async Task<IActionResult> GetOnlineIdnos(
        [FromQuery] string? idno = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 100,
        CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(TokenApiController));
        var inputParams = new { Method = nameof(GetOnlineIdnos), Idno = idno, Page = page, PageSize = pageSize };
        _logger.Trace(profiler.StartLog("Input: {@Input}"), inputParams);

        try
        {
            var result = await _tokenManagerService.GetOnlineIdnosAsync(idno, page, pageSize, ct);
            _logger.Info(profiler.StopLog("Input: {@Input}, OutputCount: {Count}, TotalCount: {TotalCount}"), inputParams, result.Items.Count, result.TotalCount);
            return Ok(result);
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Input: {@Input}, ErrorCode: {ErrorCode}"), inputParams, ex.ErrorCode);
            return MapErrorResult(ex);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Input: {@Input}, UnexpectedError: {Message}"), inputParams, ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "查詢線上 Token 清單時發生未預期錯誤。" });
        }
    }

    [HttpPost("revoke-idno")]
    public async Task<IActionResult> RevokeByIdno([FromBody] RevokeIdnoRequest? request, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(TokenApiController));
        var inputParams = new { Method = nameof(RevokeByIdno), Request = request };
        _logger.Trace(profiler.StartLog("Input: {@Input}"), inputParams);

        try
        {
            if (request is null || Util.IsEmpty(request.Idno))
            {
                var badResult = new { message = "請提供要強制過期的 IDNO。" };
                _logger.Warn(profiler.StopLog("Input: {@Input}, Output: BadRequest({@Output})"), inputParams, badResult);
                return BadRequest(badResult);
            }

            var result = await _tokenManagerService.RevokeByIdnoAsync(request.Idno, ct);
            var payload = new
            {
                success = true,
                idno = result.Idno,
                revokedCount = result.RevokedCount,
                revokedAtUtc = result.RevokedAtUtc,
                message = result.RevokedCount > 0
                    ? $"已強制過期 IDNO「{result.Idno}」共 {result.RevokedCount} 筆 Token。"
                    : $"IDNO「{result.Idno}」目前已無有效 Token，已完成索引清理。"
            };

            _logger.Info(profiler.StopLog("Input: {@Input}, Output: {@Output}"), inputParams, payload);
            return Ok(payload);
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Input: {@Input}, ErrorCode: {ErrorCode}"), inputParams, ex.ErrorCode);
            return MapErrorResult(ex);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Input: {@Input}, UnexpectedError: {Message}"), inputParams, ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "強制過期 Token 時發生未預期錯誤。" });
        }
    }

    [HttpPost("revoke-token")]
    public async Task<IActionResult> RevokeSingleToken([FromBody] RevokeTokenRequest? request, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(TokenApiController));
        var inputParams = new { Method = nameof(RevokeSingleToken), Request = request };
        _logger.Trace(profiler.StartLog("Input: {@Input}"), inputParams);

        try
        {
            var targetTokenOrId = !Util.IsEmpty(request?.TokenId)
                ? request!.TokenId
                : request?.Token;

            if (request is null || Util.IsEmpty(targetTokenOrId))
            {
                var badResult = new { message = "請提供要強制過期的 TokenId。" };
                _logger.Warn(profiler.StopLog("Input: {@Input}, Output: BadRequest({@Output})"), inputParams, badResult);
                return BadRequest(badResult);
            }

            var result = await _tokenManagerService.RevokeTokenAsync(targetTokenOrId!, ct);
            var payload = new
            {
                success = true,
                revoked = result.Revoked,
                revokedAtUtc = result.RevokedAtUtc,
                message = result.Revoked
                    ? "已強制過期該筆 Token。"
                    : "該筆 Token 已不存在或已過期。"
            };

            _logger.Info(profiler.StopLog("Input: {@Input}, Output: {@Output}"), inputParams, payload);
            return Ok(payload);
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Input: {@Input}, ErrorCode: {ErrorCode}"), inputParams, ex.ErrorCode);
            return MapErrorResult(ex);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Input: {@Input}, UnexpectedError: {Message}"), inputParams, ex.Message);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "撤銷單筆 Token 時發生未預期錯誤。" });
        }
    }

    private IActionResult MapErrorResult(GDException ex)
    {
        var code = ex.ErrorCode ?? ex.ExceptionCode?.Code ?? GDExCode.UnknownError.Code;
        var body = new { code, message = ex.Message };

        if (string.Equals(code, GDExCode.InvalidInput.Code, StringComparison.Ordinal) ||
            string.Equals(code, GDExCode.BadRequest.Code, StringComparison.Ordinal))
        {
            return BadRequest(body);
        }

        if (string.Equals(code, GDExCode.Unauthorized.Code, StringComparison.Ordinal))
        {
            return Unauthorized(body);
        }

        if (string.Equals(code, GDExCode.ServiceUnavailable.Code, StringComparison.Ordinal) ||
            string.Equals(code, GDExCode.Timeout.Code, StringComparison.Ordinal))
        {
            return StatusCode(StatusCodes.Status502BadGateway, body);
        }

        return StatusCode(StatusCodes.Status500InternalServerError, body);
    }
}
