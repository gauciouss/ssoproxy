using gd.Core;

namespace ssoproxy.Models;

/// <summary>
/// 表示登入驗證結果與 token 相關資料。
/// </summary>
public class LoginResult
{
    public bool Success { get; set; }
    public string? Token { get; set; }
    public string? ErrorMessage { get; set; }
    public string Idno { get; set; } = string.Empty;
    public int ExpiresInMinutes { get; set; } = 30;
    public string? RefreshToken { get; set; }
    public int RefreshExpiresInMinutes { get; set; }
    public DateTimeOffset? RefreshExpiresAtUtc { get; set; }

    public static implicit operator LoginResult(ResponseEntity v)
    {
        throw new NotImplementedException();
    }
}
