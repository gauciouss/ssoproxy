using System.Globalization;
using System.Security.Cryptography;
using captchaservice.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace captchaservice.Services;

/// <summary>
/// 密碼學安全驗證碼題目產生器，支援排除易混淆字元之英數文字題與非負整數簡易算術題。
/// 僅於 Testing 環境且明確設定 CaptchaService:Testing:FixedCode 時回傳確定性測試碼。
/// </summary>
public sealed class ChallengeContentGenerator : IChallengeContentGenerator
{
    public const string AllowedAlphanumericChars = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    public const int MinCodeLength = 4;
    public const int MaxCodeLength = 8;

    private readonly IHostEnvironment? _environment;
    private readonly IConfiguration? _configuration;

    public ChallengeContentGenerator(
        IHostEnvironment? environment = null,
        IConfiguration? configuration = null)
    {
        _environment = environment;
        _configuration = configuration;
    }

    public ChallengeContent Generate(ChallengeType challengeType, int codeLength)
    {
        if (TryGetTestingFixedCode(out var fixedCode))
        {
            return new ChallengeContent(ChallengeType.Alphanumeric, fixedCode, fixedCode);
        }

        return challengeType switch
        {
            ChallengeType.Math => GenerateMathChallenge(),
            _ => GenerateAlphanumericChallenge(codeLength)
        };
    }

    private bool TryGetTestingFixedCode(out string fixedCode)
    {
        fixedCode = string.Empty;

        // 雙重防禦：僅限 Testing 環境啟用確定性驗證碼，Production / Development 一律走密碼學亂數
        if (_environment is null || !_environment.IsEnvironment("Testing"))
        {
            return false;
        }

        var configured = _configuration?["CaptchaService:Testing:FixedCode"]?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(configured))
        {
            return false;
        }

        var sanitized = new string(configured.Where(char.IsLetterOrDigit).ToArray());
        if (sanitized.Length < MinCodeLength)
        {
            return false;
        }

        fixedCode = sanitized.Length > MaxCodeLength ? sanitized[..MaxCodeLength] : sanitized;
        return true;
    }

    private static ChallengeContent GenerateAlphanumericChallenge(int requestedLength)
    {
        var length = Math.Clamp(requestedLength, MinCodeLength, MaxCodeLength);
        var chars = new char[length];

        for (var i = 0; i < length; i++)
        {
            chars[i] = AllowedAlphanumericChars[RandomNumberGenerator.GetInt32(AllowedAlphanumericChars.Length)];
        }

        var code = new string(chars);
        return new ChallengeContent(ChallengeType.Alphanumeric, code, code);
    }

    private static ChallengeContent GenerateMathChallenge()
    {
        var isAddition = RandomNumberGenerator.GetInt32(2) == 0;
        if (isAddition)
        {
            var left = RandomNumberGenerator.GetInt32(1, 16);
            var right = RandomNumberGenerator.GetInt32(1, 16);
            var answer = (left + right).ToString(CultureInfo.InvariantCulture);
            return new ChallengeContent(ChallengeType.Math, $"{left}+{right}=?", answer);
        }
        else
        {
            var left = RandomNumberGenerator.GetInt32(5, 20);
            var right = RandomNumberGenerator.GetInt32(1, left + 1);
            var answer = (left - right).ToString(CultureInfo.InvariantCulture);
            return new ChallengeContent(ChallengeType.Math, $"{left}-{right}=?", answer);
        }
    }
}
