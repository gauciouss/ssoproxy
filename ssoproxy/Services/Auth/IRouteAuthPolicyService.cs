namespace ssoproxy.Services.Auth;

/// <summary>
/// 路由驗證策略放行原因列舉。
/// </summary>
public enum RouteBypassReason
{
    /// <summary>
    /// 未放行（需執行 Token 驗證）。
    /// </summary>
    None = 0,

    /// <summary>
    /// 命中路由層級免驗證設定（require_token = false）。
    /// </summary>
    RouteNoTokenRequired = 1,

    /// <summary>
    /// 命中受保護路由的免驗證路徑樣式（bypass_path_patterns）。
    /// </summary>
    RoutePatternMatched = 2
}

/// <summary>
/// 路由驗證策略評估結果。
/// </summary>
public sealed record RouteAuthPolicyDecision(
    bool RequireAuthentication,
    RouteBypassReason Reason = RouteBypassReason.None,
    string? RouteId = null,
    string? MatchedPattern = null)
{
    public static RouteAuthPolicyDecision Protected(string? routeId = null)
        => new(true, RouteBypassReason.None, routeId, null);

    public static RouteAuthPolicyDecision BypassRoute(string? routeId)
        => new(false, RouteBypassReason.RouteNoTokenRequired, routeId, null);

    public static RouteAuthPolicyDecision BypassPattern(string? routeId, string matchedPattern)
        => new(false, RouteBypassReason.RoutePatternMatched, routeId, matchedPattern);
}

/// <summary>
/// 依據命中之 YARP Route Metadata 評估當前請求是否需要 Token 驗證，並提供免驗證 Regex 樣式檢核。
/// </summary>
public interface IRouteAuthPolicyService
{
    /// <summary>
    /// 評估當前 HTTP 請求是否需要執行 Token 驗證；若未命中 YARP Route 或發生異常，預設回傳需驗證（Fail-Closed）。
    /// </summary>
    RouteAuthPolicyDecision Evaluate(HttpContext context);

    /// <summary>
    /// 驗證多行免驗證路徑 Regex 樣式清單，回傳錯誤訊息集合（空集合表示全部合法）。
    /// </summary>
    IReadOnlyList<string> ValidatePatterns(string? rawPatterns);
}
