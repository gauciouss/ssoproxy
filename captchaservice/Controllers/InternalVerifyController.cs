using captchaservice.Core;
using captchaservice.Filters;
using captchaservice.Models;
using captchaservice.Services;
using gd.Core;
using gd.Util;
using Microsoft.AspNetCore.Mvc;
using NLog;

namespace captchaservice.Controllers;

/// <summary>
/// 內部一次性驗證校驗控制器（僅限內部網路呼叫，須通過 ApiKeyAuthFilter 鑑權）。
/// </summary>
[ApiController]
[Route("internal/v1/challenges")]
[ServiceFilter(typeof(ApiKeyAuthFilter))]
public sealed class InternalVerifyController : ControllerBase
{
    private readonly IChallengeService _challengeService;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public InternalVerifyController(IChallengeService challengeService)
    {
        _challengeService = challengeService ?? throw new ArgumentNullException(nameof(challengeService));
    }

    [HttpPost("verify")]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<ActionResult<ResponseEntity>> Verify(
        [FromBody] ApiRequestEnvelope<VerifyChallengeRequest>? envelope,
        CancellationToken ct)
    {
        var profiler = new Profiler(nameof(InternalVerifyController));
        var authenticatedAppId = HttpContext.Items[ApiKeyAuthFilter.AuthenticatedAppIdItemKey] as string;
        _logger.Trace(
            profiler.StartLog("Verify request received. authenticatedAppId={AuthenticatedAppId}, appId={AppId}, scene={Scene}, captchaId={CaptchaId}"),
            authenticatedAppId,
            envelope?.Body?.AppId,
            envelope?.Body?.Scene,
            envelope?.Body?.CaptchaId);

        if (envelope?.Body is null)
        {
            _logger.Warn(profiler.StopLog("[CAPTCHA_BAD_REQUEST] Missing request body on verify endpoint."));
            throw new GDException(CaptchaExCode.InvalidRequestPayload);
        }

        var result = await _challengeService.VerifyAsync(envelope.Body, authenticatedAppId ?? string.Empty, ct);
        profiler.Stop();

        var exCode = result.Verified ? GDExCode.Success : CaptchaExCode.VerificationFailed;
        var responseEntity = new ResponseEntity(result, exCode, profiler.ExecutionTime);
        _logger.Trace(profiler.StopLog("Verify request completed. verified={Verified}"), result.Verified);
        return Ok(responseEntity);
    }
}
