namespace ssoproxy.Services.Auth;

/// <summary>
/// 圖形驗證碼驗證服務介面（委派獨立驗證碼微服務執行伺服器端一次性校驗）。
/// </summary>
public interface ICaptchaService
{
    /// <summary>
    /// 驗證使用者輸入的圖形驗證碼（原子讀取並立即刪除，僅能驗證一次）。
    /// </summary>
    Task<bool> ValidateAsync(string? captchaId, string? userInput, CancellationToken ct = default);
}
