using ssoproxy.Models;

namespace ssoproxy.Services.Auth;

public interface ITokenService
{
    /// <summary>
    /// 驗證 token
    /// </summary>
    /// <param name="authHeader">Authorization Header</param>
    /// <returns>對應的使用者 JSON，若無效則回傳 null 或拋出 GDException</returns>
    Task<string?> ValidateTokenAsync(string? authHeader);

    /// <summary>
    /// 檢查 JWE Token 是否有效
    /// </summary>
    /// <param name="token">JWE Token</param>
    /// <returns>True if the token is valid, False otherwise</returns>
    bool CheckJWEToken(string token);

    /// <summary>
    /// 在 Redis 儲存 token 對應的使用者資訊，並同步更新線上 idno 索引
    /// </summary>
    Task AddTokenAsync(string token, string userJson, TimeSpan? expiry = null);

    /// <summary>
    /// 從 Redis 移除 token 並同步更新線上 idno 索引
    /// </summary>
    Task<bool> RemoveTokenAsync(string token);

    /// <summary>
    /// 產生 JWE token
    /// </summary>
    string GenerateJweToken(params string[] idno);

    /// <summary>
    /// 分頁查詢目前線上所有有效 idno 清單，可選依 idno 關鍵字篩選
    /// </summary>
    Task<OnlineTokenPageResult> GetOnlineIdnosAsync(string? idnoKeyword = null, int page = 1, int pageSize = 100);

    /// <summary>
    /// 強制過期指定 idno 的所有有效 Token
    /// </summary>
    Task<RevokeIdnoTokensResult> RevokeTokensByIdnoAsync(string idno);

    /// <summary>
    /// 強制過期單筆指定 Token
    /// </summary>
    Task<RevokeSingleTokenResult> RevokeSingleTokenAsync(string token);
}
