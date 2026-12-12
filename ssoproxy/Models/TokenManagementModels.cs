namespace ssoproxy.Models;

public sealed class OnlineTokenPageResult
{
    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = 100;

    public int TotalCount { get; set; }

    public int TotalPages { get; set; }

    public List<OnlineIdnoSummary> Items { get; set; } = new();
}

public sealed class OnlineIdnoSummary
{
    public string Idno { get; set; } = string.Empty;

    public int ActiveTokenCount { get; set; }

    public DateTimeOffset? LatestIssuedAtUtc { get; set; }

    public DateTimeOffset? LatestExpiresAtUtc { get; set; }

    public long MaxRemainingSeconds { get; set; }

    public List<ActiveTokenDetail> Tokens { get; set; } = new();
}

public sealed class ActiveTokenDetail
{
    public string TokenId { get; set; } = string.Empty;

    public string MaskedToken { get; set; } = string.Empty;

    public DateTimeOffset? IssuedAtUtc { get; set; }

    public DateTimeOffset? ExpiresAtUtc { get; set; }

    public long RemainingSeconds { get; set; }
}

public sealed class RevokeIdnoRequest
{
    public string Idno { get; set; } = string.Empty;
}

public sealed class RevokeTokenRequest
{
    public string TokenId { get; set; } = string.Empty;

    public string? Token { get; set; }
}

public sealed class RevokeIdnoTokensResult
{
    public string Idno { get; set; } = string.Empty;

    public int RevokedCount { get; set; }

    public DateTimeOffset RevokedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RevokeSingleTokenResult
{
    public bool Revoked { get; set; }

    public DateTimeOffset RevokedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
