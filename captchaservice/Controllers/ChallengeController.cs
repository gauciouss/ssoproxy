using captchaservice.Core;
using captchaservice.Models;
using captchaservice.Services;
using gd.Core;
using gd.Util;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using NLog;

namespace captchaservice.Controllers;

/// <summary>
/// 公開圖形驗證碼產生控制器（對外透過 Nginx 開放，受 CORS 與雙層限流保護）。
/// </summary>
[ApiController]
[Route("api/v1/challenges")]
[EnableCors("PublicCaptchaCors")]
public sealed class ChallengeController : ControllerBase
{
    private readonly IChallengeService _challengeService;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public ChallengeController(IChallengeService challengeService)
    {
        _challengeService = challengeService ?? throw new ArgumentNullException(nameof(challengeService));
    }

    [HttpPost]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<ActionResult<ResponseEntity>> Generate(
        [FromBody] ApiRequestEnvelope<GenerateChallengeRequest>? envelope,
        CancellationToken ct)
    {
        var profiler = new Profiler(nameof(ChallengeController));
        // 僅採用經 ForwardedHeadersMiddleware（受信任代理）解析後的 RemoteIpAddress，絕不直接信任原始 X-Forwarded-For
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        _logger.Trace(profiler.StartLog("Generate request received. appId={AppId}, scene={Scene}, clientIp={ClientIp}"), envelope?.Body?.AppId, envelope?.Body?.Scene, clientIp);

        if (envelope?.Body is null)
        {
            _logger.Warn(profiler.StopLog("[CAPTCHA_BAD_REQUEST] Missing request body on generate endpoint."));
            throw new GDException(CaptchaExCode.InvalidRequestPayload);
        }

        var result = await _challengeService.GenerateAsync(envelope.Body, clientIp, ct);

        Response.Headers.CacheControl = "no-store, no-cache, max-age=0";
        Response.Headers.Pragma = "no-cache";

        profiler.Stop();
        var responseEntity = new ResponseEntity(result, GDExCode.Success, profiler.ExecutionTime);
        _logger.Trace(profiler.StopLog("Generate request succeeded. captchaId={CaptchaId}"), result.CaptchaId);
        return Ok(responseEntity);
    }
}
