using System.Security.Cryptography;
using System.Text;
using gd.Core;
using gd.Util;
using NLog;
using ssoproxy.Core;
using ssoproxy.Repository.Redis;

namespace ssoproxy.Services.Auth;

/// <summary>
/// 伺服器端一次性圖形驗證碼服務（使用 RandomNumberGenerator 產生並儲存於 Redis，驗證一次即刪）。
/// </summary>
public sealed class CaptchaService : ICaptchaService
{
    public const string CaptchaRedisKeyPrefix = "ssoproxy:captcha:";
    private const string CaptchaAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const int CaptchaLength = 4;
    private const int DefaultExpirySeconds = 180;

    private readonly IRedisDatabase _redisDb;
    private readonly TimeSpan _captchaExpiry;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public CaptchaService(IRedisDatabase redisDb, IConfiguration configuration)
    {
        _redisDb = redisDb ?? throw new ArgumentNullException(nameof(redisDb));
        ArgumentNullException.ThrowIfNull(configuration);

        var configuredSeconds = configuration.GetValue<int?>("Security:CaptchaExpirySeconds");
        var effectiveSeconds = configuredSeconds.HasValue && configuredSeconds.Value > 0
            ? configuredSeconds.Value
            : DefaultExpirySeconds;
        _captchaExpiry = TimeSpan.FromSeconds(effectiveSeconds);
    }

    public async Task<CaptchaChallenge> GenerateCaptchaAsync(CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(CaptchaService));
        var inputParams = new { Method = nameof(GenerateCaptchaAsync) };
        _logger.Trace(profiler.StartLog("Generating server-side CAPTCHA. Input: {@Input}"), inputParams);

        try
        {
            ct.ThrowIfCancellationRequested();

            var codeChars = new char[CaptchaLength];
            for (var i = 0; i < CaptchaLength; i++)
            {
                codeChars[i] = CaptchaAlphabet[RandomNumberGenerator.GetInt32(CaptchaAlphabet.Length)];
            }

            var code = new string(codeChars);
            var captchaId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            var redisKey = GetCaptchaRedisKey(captchaId);

            await _redisDb.SetStringAsync(redisKey, code, _captchaExpiry);

            var svg = BuildCaptchaSvg(code);
            var imageDataUri = $"data:image/svg+xml;base64,{Convert.ToBase64String(Encoding.UTF8.GetBytes(svg))}";
            var challenge = new CaptchaChallenge(captchaId, imageDataUri);

            _logger.Info(profiler.StopLog("Generated server-side CAPTCHA. CaptchaId: {CaptchaId}"), captchaId);
            return challenge;
        }
        catch (OperationCanceledException ex)
        {
            _logger.Error(ex, profiler.StopLog("CAPTCHA generation cancelled. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.Timeout, ex);
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to generate CAPTCHA. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Redis error while generating CAPTCHA. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    public async Task<bool> ValidateAndConsumeAsync(string? captchaId, string? captchaInput, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(CaptchaService));
        var inputParams = new { Method = nameof(ValidateAndConsumeAsync), CaptchaId = captchaId };
        _logger.Trace(profiler.StartLog("Validating server-side CAPTCHA. Input: {@Input}"), inputParams);

        try
        {
            ct.ThrowIfCancellationRequested();

            if (Util.IsEmpty(captchaId))
            {
                _logger.Info(profiler.StopLog("Empty captchaId. Input: {@Input}, Output: false"), inputParams);
                return false;
            }

            var redisKey = GetCaptchaRedisKey(captchaId!.Trim());
            var expectedCode = await _redisDb.GetStringAsync(redisKey);

            // 一次性原則：無論驗證成功或失敗都立即刪除，防止重放與同一 captchaId 暴力枚舉
            await _redisDb.RemoveAsync(redisKey);

            if (Util.IsEmpty(expectedCode) || Util.IsEmpty(captchaInput))
            {
                _logger.Info(profiler.StopLog("CAPTCHA missing/expired or empty input. Input: {@Input}, Output: false"), inputParams);
                return false;
            }

            var expectedBytes = Encoding.UTF8.GetBytes(expectedCode!.Trim().ToUpperInvariant());
            var actualBytes = Encoding.UTF8.GetBytes(captchaInput!.Trim().ToUpperInvariant());
            var matched = expectedBytes.Length == actualBytes.Length
                && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);

            _logger.Info(profiler.StopLog("Validated server-side CAPTCHA. Input: {@Input}, Output: {Matched}"), inputParams, matched);
            return matched;
        }
        catch (OperationCanceledException ex)
        {
            _logger.Error(ex, profiler.StopLog("CAPTCHA validation cancelled. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.Timeout, ex);
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to validate CAPTCHA. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Redis error while validating CAPTCHA. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    private static string GetCaptchaRedisKey(string captchaId)
    {
        return $"{CaptchaRedisKeyPrefix}{captchaId}";
    }

    private static string BuildCaptchaSvg(string code)
    {
        var sb = new StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"120\" height=\"38\" viewBox=\"0 0 120 38\">");
        sb.Append("<rect width=\"120\" height=\"38\" fill=\"#f8f9fa\" rx=\"4\"/>");

        for (var i = 0; i < 4; i++)
        {
            var x1 = RandomNumberGenerator.GetInt32(0, 120);
            var y1 = RandomNumberGenerator.GetInt32(0, 38);
            var x2 = RandomNumberGenerator.GetInt32(0, 120);
            var y2 = RandomNumberGenerator.GetInt32(0, 38);
            var color = GetRandomRgb(120, 200);
            sb.Append($"<line x1=\"{x1}\" y1=\"{y1}\" x2=\"{x2}\" y2=\"{y2}\" stroke=\"{color}\" stroke-width=\"1.2\"/>");
        }

        for (var i = 0; i < 24; i++)
        {
            var cx = RandomNumberGenerator.GetInt32(2, 118);
            var cy = RandomNumberGenerator.GetInt32(2, 36);
            var color = GetRandomRgb(150, 220);
            sb.Append($"<circle cx=\"{cx}\" cy=\"{cy}\" r=\"1\" fill=\"{color}\"/>");
        }

        for (var i = 0; i < code.Length; i++)
        {
            var x = 16 + (i * 25) + RandomNumberGenerator.GetInt32(-2, 4);
            var y = 25 + RandomNumberGenerator.GetInt32(-3, 4);
            var angle = RandomNumberGenerator.GetInt32(-18, 19);
            var color = GetRandomRgb(20, 100);
            sb.Append($"<text x=\"{x}\" y=\"{y}\" fill=\"{color}\" font-family=\"Courier New, monospace\" font-size=\"23\" font-weight=\"bold\" transform=\"rotate({angle} {x} {y})\">{code[i]}</text>");
        }

        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string GetRandomRgb(int min, int max)
    {
        var r = RandomNumberGenerator.GetInt32(min, max);
        var g = RandomNumberGenerator.GetInt32(min, max);
        var b = RandomNumberGenerator.GetInt32(min, max);
        return $"rgb({r},{g},{b})";
    }
}
