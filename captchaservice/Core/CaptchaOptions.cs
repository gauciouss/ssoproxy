using captchaservice.Models;

namespace captchaservice.Core;

public sealed class CaptchaServiceOptions
{
    public const string SectionName = "CaptchaService";

    public List<string> TrustedProxies { get; set; } = [];

    public RateLimitOptions RateLimit { get; set; } = new();

    public List<CaptchaAppConfig> Apps { get; set; } = [];
}

public sealed class RateLimitOptions
{
    public int WindowSeconds { get; set; } = 60;

    public int IpLimitPerWindow { get; set; } = 30;
}

public sealed class CaptchaAppConfig
{
    public string AppId { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public string ApiKey { get; set; } = string.Empty;

    public string DefaultScene { get; set; } = "default";

    public List<string> AllowedScenes { get; set; } = [];

    public ChallengeType ChallengeType { get; set; } = ChallengeType.Alphanumeric;

    public int CodeLength { get; set; } = 4;

    public int ExpirySeconds { get; set; } = 180;

    public int AppLimitPerWindow { get; set; } = 300;

    public List<string> AllowedOrigins { get; set; } = [];
}
