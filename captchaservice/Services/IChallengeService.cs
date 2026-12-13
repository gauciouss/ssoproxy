using captchaservice.Models;

namespace captchaservice.Services;

public interface IChallengeService
{
    Task<GenerateChallengeResponse> GenerateAsync(
        GenerateChallengeRequest request,
        string clientIp,
        CancellationToken ct = default);

    Task<VerifyChallengeResponse> VerifyAsync(
        VerifyChallengeRequest request,
        string authenticatedAppId,
        CancellationToken ct = default);
}
