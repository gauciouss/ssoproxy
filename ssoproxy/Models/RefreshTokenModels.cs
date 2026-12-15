namespace ssoproxy.Models;

/// <summary>
/// 顯式刷新 Token API（POST /api/auth/refresh）之請求本文模型。
/// </summary>
public sealed class RefreshTokenRequest
{
    public string? RefreshToken { get; set; }
}

/// <summary>
/// 雙憑證（Access Token + Refresh Token）簽發或輪換結果模型。
/// </summary>
public sealed class TokenPairResult
{
    public string AccessToken { get; set; } = string.Empty;
    public int AccessExpiresInMinutes { get; set; }
    public DateTimeOffset AccessExpiresAtUtc { get; set; }
    public string RefreshToken { get; set; } = string.Empty;
    public int RefreshExpiresInMinutes { get; set; }
    public DateTimeOffset RefreshExpiresAtUtc { get; set; }
    public string FamilyId { get; set; } = string.Empty;
    public string Idno { get; set; } = string.Empty;
    public string UserJson { get; set; } = string.Empty;
}

/// <summary>
/// 儲存於 Redis（ssoproxy:refresh:{refreshHash}）的有效 Refresh Token 主紀錄。
/// </summary>
internal sealed class RefreshTokenRecord
{
    public string Idno { get; set; } = string.Empty;
    public string UserJson { get; set; } = string.Empty;
    public string FamilyId { get; set; } = string.Empty;
    public string AccessTokenId { get; set; } = string.Empty;
    public DateTimeOffset IssuedAtUtc { get; set; }
    public DateTimeOffset AbsoluteExpiresAtUtc { get; set; }
}

/// <summary>
/// 儲存於 Redis（ssoproxy:refresh:used:{refreshHash}）的已消耗 Refresh Token 寬限期與重放偵測紀錄。
/// </summary>
internal sealed class UsedRefreshRecord
{
    public string Idno { get; set; } = string.Empty;
    public string FamilyId { get; set; } = string.Empty;
    public DateTimeOffset RotatedAtUtc { get; set; }
    public DateTimeOffset GraceUntilUtc { get; set; }
    public string EncryptedGraceResult { get; set; } = string.Empty;
}
