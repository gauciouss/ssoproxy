namespace ssoproxy.Services.Auth;

/// <summary>
/// 伺服器端圖形驗證碼挑戰資料。
/// </summary>
public sealed record CaptchaChallenge(
    string CaptchaId,
    byte[] PngBytes,
    string ImageDataUrl,
    int ExpiresInSeconds);
