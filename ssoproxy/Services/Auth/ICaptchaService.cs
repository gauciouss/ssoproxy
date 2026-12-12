namespace ssoproxy.Services.Auth;

/// <summary>
/// 伺服器端一次性圖形驗證碼服務介面。
/// </summary>
public interface ICaptchaService
{
    /// <summary>
    /// 產生新的圖形驗證碼挑戰並將答案雜湊存入 Redis。
    /// </summary>
    Task<CaptchaChallenge> GenerateAsync();

    /// <summary>
    /// 驗證使用者輸入的圖形驗證碼（原子讀取並立即刪除，僅能驗證一次）。
    /// </summary>
    Task<bool> ValidateAsync(string? captchaId, string? userInput);
}
