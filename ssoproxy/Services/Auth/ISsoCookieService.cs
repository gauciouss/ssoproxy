namespace ssoproxy.Services.Auth;

/// <summary>
/// 統一管理 SSO Token Cookie 的讀取、寫入與刪除，落實最小權限 Domain Scope 與 __Host- 前綴保護。
/// </summary>
public interface ISsoCookieService
{
    /// <summary>
    /// 嘗試從請求 Cookie 取得 Token（優先讀取 __Host-sso_token，其次讀取 sso_token）。
    /// </summary>
    bool TryGetToken(HttpRequest request, out string? token);

    /// <summary>
    /// 寫入 SSO Token Cookie（無跨子網域設定且為 Secure 時自動使用 __Host-sso_token）。
    /// </summary>
    void AppendTokenCookie(HttpContext context, string token, int expiresInMinutes);

    /// <summary>
    /// 同步刪除瀏覽器端所有對應的 SSO Token Cookie（含 __Host-sso_token 與 sso_token）。
    /// </summary>
    void DeleteTokenCookie(HttpContext context);

    /// <summary>
    /// 計算目前請求應使用的有效 Cookie 名稱。
    /// </summary>
    string GetEffectiveCookieName(HttpContext context);

    /// <summary>
    /// 解析目前請求允許套用的 Cookie Domain（預設為 null 即 Host-Only，僅在白名單允許時才啟用跨子網域）。
    /// </summary>
    string? ResolveCookieDomain(HttpContext context);

    /// <summary>
    /// 判斷目前請求是否應設定 Cookie Secure 旗標。
    /// </summary>
    bool ShouldUseSecureCookie(HttpContext context);
}
