namespace ssoproxy.Services.Auth;

public interface ITokenService
{

    /// <summary>
    /// 驗證 token
    /// </summary>
    /// <param name="authHeader">Authorization Header</param>
    /// <returns>True if the token is valid, False otherwise</returns>
    Task<string?> ValidateTokenAsync(string? authHeader);

    /// <summary>
    /// 檢查 JWE Token 是否有效
    /// </summary>
    /// <param name="token">JWE Token</param>
    /// <returns>True if the token is valid, False otherwise</returns>
    bool CheckJWEToken(string token);

    /// <summary>
    /// 在 Redis 儲存 token 對應的使用者資訊，expiry 可選
    /// </summary>
    /// <param name="token"></param>
    /// <param name="userJson"></param>
    /// <param name="expiry"></param>
    /// <returns></returns>
    Task AddTokenAsync(string token, string userJson, TimeSpan? expiry = null);

    /// <summary>
    /// 從 Redis 移除 token
    /// </summary>
    /// <param name="token"></param>
    /// <returns></returns>
    Task<bool> RemoveTokenAsync(string token);

    /// <summary>
    /// 產生 JWE token
    /// </summary>
    /// <param name="idno"></param>
    /// <returns></returns>
    string GenerateJweToken(params string[] idno);


}
