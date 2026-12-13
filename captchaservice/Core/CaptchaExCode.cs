using gd.Core;

namespace captchaservice.Core;

/// <summary>
/// 獨立圖形驗證碼服務專屬錯誤代碼定義。
/// </summary>
public sealed class CaptchaExCode : GDExCode
{
    public static readonly GDExCode InvalidAppId = new("CAP-001", "無效或未啟用的系統識別碼");
    public static readonly GDExCode InvalidScene = new("CAP-002", "不允許的驗證碼使用情境");
    public static readonly GDExCode RateLimitExceeded = new("CAP-003", "請求過於頻繁，請稍後再試");
    public static readonly GDExCode VerificationFailed = new("CAP-004", "圖形驗證碼無效或已過期");
    public static readonly GDExCode MissingOrInvalidApiKey = new("CAP-005", "缺少或無效的服務認證金鑰");
    public static readonly GDExCode AppIdMismatch = new("CAP-006", "認證金鑰與請求系統識別碼不符或系統已停用");
    public static readonly GDExCode InvalidRequestPayload = new("CAP-007", "請求資料格式不合法");
    public static readonly GDExCode RedisUnavailable = new("CAP-008", "驗證碼快取服務暫時無法使用");
    public static readonly GDExCode RenderFailed = new("CAP-009", "圖形驗證碼繪製失敗");
}
