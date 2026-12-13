using gd.Core;
using gd.Util;
using NLog;
using ssoproxy.Core;
using ssoproxy.Proxy;

namespace ssoproxy.Services.Auth;

/// <summary>
/// 透過 ICaptchaServiceProxy 呼叫獨立圖形驗證碼服務執行一次性校驗。
/// </summary>
public sealed class CaptchaService : ICaptchaService
{
    private const int CaptchaIdHexLength = 32;

    private readonly ICaptchaServiceProxy _captchaServiceProxy;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public CaptchaService(ICaptchaServiceProxy captchaServiceProxy)
    {
        _captchaServiceProxy = captchaServiceProxy ?? throw new ArgumentNullException(nameof(captchaServiceProxy));
    }

    public async Task<bool> ValidateAsync(string? captchaId, string? userInput, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(CaptchaService));
        _logger.Trace(profiler.StartLog("ValidateAsync captchaId={CaptchaId}"), captchaId);

        if (!IsValidCaptchaId(captchaId) || StringUtil.IsNullOrWhiteSpace(userInput))
        {
            _logger.Info(profiler.StopLog("[SSO_CAPTCHA_VERIFY_FAIL] Missing or malformed captchaId/userInput."));
            return false;
        }

        try
        {
            var result = await _captchaServiceProxy.VerifyAsync(captchaId!.Trim().ToLowerInvariant(), userInput!.Trim(), ct);
            _logger.Trace(profiler.StopLog("ValidateAsync completed. verified={Verified}"), result);
            return result;
        }
        catch (GDException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("[SSO_CAPTCHA_ERROR] Unexpected error during CAPTCHA validation."));
            throw new GDException(SsoProxyCode.CaptchaServiceUnavailable, ex);
        }
    }

    private static bool IsValidCaptchaId(string? captchaId)
    {
        if (StringUtil.IsNullOrWhiteSpace(captchaId))
        {
            return false;
        }

        var trimmed = captchaId!.Trim();
        if (trimmed.Length != CaptchaIdHexLength)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            var isHexDigit = (ch >= '0' && ch <= '9') ||
                             (ch >= 'a' && ch <= 'f') ||
                             (ch >= 'A' && ch <= 'F');
            if (!isHexDigit)
            {
                return false;
            }
        }

        return true;
    }
}
