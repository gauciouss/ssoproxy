using captchaservice.Models;

namespace captchaservice.Services;

public interface IChallengeContentGenerator
{
    ChallengeContent Generate(ChallengeType challengeType, int codeLength);
}
