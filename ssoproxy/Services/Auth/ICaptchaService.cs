namespace ssoproxy.Services.Auth;

/// <summary>
/// 伺服器端一次性圖形驗證碼挑戰結果（僅回傳識別碼與圖片資料，不回傳答案明文）。
/// </summary>
public sealed record CaptchaChallenge(string CaptchaId, string ImageDataUri);

public interface ICaptchaService
{
    /// <summary>
    /// 使用密碼學安全亂數產生一次性圖形驗證碼，將答案存於 Redis 並回傳驗證碼識別碼與圖片。
    /// </summary>
    Task<CaptchaChallenge> GenerateCaptchaAsync(CancellationToken ct = default);

    /// <summary>
    /// 驗證使用者輸入的驗證碼並立即銷毀 Redis 紀錄（單次有效，防止重放與暴力嘗試）。
    /// </summary>
    Task<bool> ValidateAndConsumeAsync(string? captchaId, string? captchaInput, CancellationToken ct = default);
}
