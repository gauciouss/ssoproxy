using System.Globalization;
using System.Security.Cryptography;
using captchaservice.Models;

namespace captchaservice.Services;

/// <summary>
/// 密碼學安全驗證碼題目產生器，支援排除易混淆字元之英數文字題與非負整數簡易算術題。
/// </summary>
public sealed class ChallengeContentGenerator : IChallengeContentGenerator
{
    public const string AllowedAlphanumericChars = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    public const int MinCodeLength = 4;
    public const int MaxCodeLength = 8;

    public ChallengeContent Generate(ChallengeType challengeType, int codeLength)
    {
        return challengeType switch
        {
            ChallengeType.Math => GenerateMathChallenge(),
            _ => GenerateAlphanumericChallenge(codeLength)
        };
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
