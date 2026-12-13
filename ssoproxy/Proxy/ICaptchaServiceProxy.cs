namespace ssoproxy.Proxy;

/// <summary>
/// 獨立圖形驗證碼服務內部 HTTP 代理介面。
/// </summary>
public interface ICaptchaServiceProxy
{
    /// <summary>
    /// 呼叫獨立圖形驗證碼服務內部 /verify 端點執行一次性驗證（異常時拋出 GDException 維持 Fail-Closed）。
    /// </summary>
    Task<bool> VerifyAsync(string captchaId, string userInput, CancellationToken ct = default);
}
