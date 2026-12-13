namespace captchaservice.Models;

/// <summary>
/// 對應 gd.Core.RequestEntity 契約之泛型請求封裝，供 Controller 強型別反序列化使用。
/// </summary>
public sealed class ApiRequestEnvelope<TBody>
{
    public Dictionary<string, object?> Header { get; set; } = [];

    public TBody? Body { get; set; }
}

public sealed class GenerateChallengeRequest
{
    public string? AppId { get; set; }

    public string? Scene { get; set; }
}

public sealed class GenerateChallengeResponse
{
    public string CaptchaId { get; set; } = string.Empty;

    public string ImageDataUrl { get; set; } = string.Empty;

    public int ExpiresInSeconds { get; set; }

    public string ChallengeType { get; set; } = string.Empty;
}

public sealed class VerifyChallengeRequest
{
    public string? AppId { get; set; }

    public string? Scene { get; set; }

    public string? CaptchaId { get; set; }

    public string? UserInput { get; set; }
}

public sealed class VerifyChallengeResponse
{
    public bool Verified { get; set; }
}

public sealed record ChallengeContent(
    ChallengeType ChallengeType,
    string DisplayText,
    string NormalizedAnswer);

public sealed record RateLimitCheckResult(
    long CurrentCount,
    int RetryAfterSeconds);
