using System.Security.Cryptography;
using System.Text;
using gd.Core;
using NLog;
using ssoproxy.Core;
using ssoproxy.Repository.Redis;

namespace ssoproxy.Services.Auth;

/// <summary>
/// 伺服器端一次性圖形驗證碼服務實作，使用 RandomNumberGenerator 產生驗證碼、純 C# PNG 繪製，並以 Redis GETDEL 確保僅能驗證一次。
/// </summary>
public sealed class CaptchaService : ICaptchaService
{
    public const string CaptchaRedisKeyPrefix = "ssoproxy:captcha:";
    private const string AllowedChars = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const int DefaultCodeLength = 4;
    private const int DefaultExpirySeconds = 180;
    private const int CaptchaIdHexLength = 32;

    private readonly IRedisDatabase _redisDb;
    private readonly int _codeLength;
    private readonly int _expirySeconds;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public CaptchaService(IRedisDatabase redisDb, IConfiguration configuration)
    {
        _redisDb = redisDb ?? throw new ArgumentNullException(nameof(redisDb));
        ArgumentNullException.ThrowIfNull(configuration);

        var configuredLength = configuration.GetValue<int?>("Captcha:CodeLength") ?? DefaultCodeLength;
        _codeLength = Math.Clamp(configuredLength, 4, 8);

        var configuredExpiry = configuration.GetValue<int?>("Captcha:ExpirySeconds") ?? DefaultExpirySeconds;
        _expirySeconds = Math.Clamp(configuredExpiry, 30, 600);
    }

    public async Task<CaptchaChallenge> GenerateAsync()
    {
        var (challenge, _) = await GenerateInternalAsync();
        return challenge;
    }

    internal async Task<(CaptchaChallenge Challenge, string Code)> GenerateWithCodeForTestAsync()
    {
        return await GenerateInternalAsync();
    }

    public async Task<bool> ValidateAsync(string? captchaId, string? userInput)
    {
        if (!IsValidCaptchaId(captchaId))
        {
            return false;
        }

        var normalizedId = captchaId!.Trim().ToLowerInvariant();
        string? storedHashHex;

        try
        {
            // 原子讀取並立即刪除，無論輸入是否正確都只能嘗試一次，防止重放與暴力猜測
            storedHashHex = await _redisDb.GetDeleteStringAsync($"{CaptchaRedisKeyPrefix}{normalizedId}");
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "[SSO_CAPTCHA_ERROR] Redis error while validating captchaId {CaptchaId}", normalizedId);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }

        if (string.IsNullOrWhiteSpace(storedHashHex) || string.IsNullOrWhiteSpace(userInput))
        {
            return false;
        }

        byte[] storedHashBytes;
        try
        {
            storedHashBytes = Convert.FromHexString(storedHashHex.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        var normalizedInput = userInput.Trim().ToUpperInvariant();
        var candidateHashBytes = ComputeAnswerHashBytes(normalizedId, normalizedInput);

        return candidateHashBytes.Length == storedHashBytes.Length &&
               CryptographicOperations.FixedTimeEquals(candidateHashBytes, storedHashBytes);
    }

    private async Task<(CaptchaChallenge Challenge, string Code)> GenerateInternalAsync()
    {
        var code = GenerateRandomCode(_codeLength);
        var captchaId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var answerHashHex = Convert.ToHexString(ComputeAnswerHashBytes(captchaId, code));

        try
        {
            await _redisDb.SetStringAsync(
                $"{CaptchaRedisKeyPrefix}{captchaId}",
                answerHashHex,
                TimeSpan.FromSeconds(_expirySeconds));
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "[SSO_CAPTCHA_ERROR] Redis error while storing captchaId {CaptchaId}", captchaId);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }

        var pngBytes = CaptchaPngRenderer.Render(code);
        var imageDataUrl = $"data:image/png;base64,{Convert.ToBase64String(pngBytes)}";
        var challenge = new CaptchaChallenge(captchaId, pngBytes, imageDataUrl, _expirySeconds);

        _logger.Debug("[SSO_CAPTCHA_GENERATED] Generated server-side captcha challenge {CaptchaId}, expires in {ExpirySeconds}s.", captchaId, _expirySeconds);
        return (challenge, code);
    }

    private static string GenerateRandomCode(int length)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = AllowedChars[RandomNumberGenerator.GetInt32(AllowedChars.Length)];
        }

        return new string(chars);
    }

    private static byte[] ComputeAnswerHashBytes(string captchaId, string normalizedCode)
    {
        return SHA256.HashData(Encoding.UTF8.GetBytes($"{captchaId}:{normalizedCode}"));
    }

    private static bool IsValidCaptchaId(string? captchaId)
    {
        if (string.IsNullOrWhiteSpace(captchaId))
        {
            return false;
        }

        var trimmed = captchaId.Trim();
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
