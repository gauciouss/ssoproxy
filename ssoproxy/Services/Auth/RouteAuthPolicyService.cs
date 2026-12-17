using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using gd.Util;
using NLog;
using ssoproxy.Repository.Proxy;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Model;

namespace ssoproxy.Services.Auth;

/// <summary>
/// 依據命中之 YARP Route Metadata（RequireToken、BypassPathPatterns）評估請求是否免除 Token 驗證。
/// 採用 Fail-Closed 原則：未命中 Route、Metadata 缺失或 Regex 異常／逾時一律要求驗證。
/// </summary>
public sealed class RouteAuthPolicyService : IRouteAuthPolicyService
{
    private const int MaxPatternCacheEntries = 256;
    private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(100);
    private static readonly RegexOptions CompiledRegexOptions =
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly RegexOptions ValidationRegexOptions =
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    private readonly ConcurrentDictionary<string, IReadOnlyList<(string Pattern, Regex Regex)>> _patternCache =
        new(StringComparer.Ordinal);

    /// <summary>
    /// 評估當前請求是否需要驗證 Token。
    /// </summary>
    public RouteAuthPolicyDecision Evaluate(HttpContext context)
    {
        var profiler = new Profiler(nameof(RouteAuthPolicyService));
        var requestPath = context?.Request.Path.Value ?? string.Empty;
        var inputParams = new { Method = nameof(Evaluate), Path = requestPath };
        _logger.Trace(profiler.StartLog("Evaluating route auth policy. Input: {@Input}"), inputParams);

        if (context is null)
        {
            profiler.Stop();
            var fallbackDecision = RouteAuthPolicyDecision.Protected();
            _logger.Warn(profiler.StopLog("HttpContext is null; defaulting to protected. Input: {@Input}, Output: {@Output}"), inputParams, fallbackDecision);
            return fallbackDecision;
        }

        var endpoint = context.GetEndpoint();
        var routeConfig = endpoint?.Metadata.GetMetadata<RouteModel>()?.Config
            ?? endpoint?.Metadata.GetMetadata<RouteConfig>();

        if (routeConfig is null)
        {
            profiler.Stop();
            var noRouteDecision = RouteAuthPolicyDecision.Protected();
            _logger.Debug(profiler.StopLog("No YARP RouteConfig found on endpoint; defaulting to protected. Input: {@Input}, Output: {@Output}"), inputParams, noRouteDecision);
            return noRouteDecision;
        }

        var metadata = routeConfig.Metadata;
        if (metadata is null)
        {
            profiler.Stop();
            var noMetadataDecision = RouteAuthPolicyDecision.Protected(routeConfig.RouteId);
            _logger.Debug(profiler.StopLog("No Metadata on route; defaulting to protected. Input: {@Input}, Output: {@Output}"), inputParams, noMetadataDecision);
            return noMetadataDecision;
        }

        if (metadata.TryGetValue(ReverseProxySqlConfigLoader.RequireTokenMetadataKey, out var requireTokenRaw) &&
            bool.TryParse(requireTokenRaw, out var requireToken) &&
            !requireToken)
        {
            profiler.Stop();
            var bypassRouteDecision = RouteAuthPolicyDecision.BypassRoute(routeConfig.RouteId);
            _logger.Debug(profiler.StopLog("Route configured as public (RequireToken=false). Input: {@Input}, Output: {@Output}"), inputParams, bypassRouteDecision);
            return bypassRouteDecision;
        }

        if (!metadata.TryGetValue(ReverseProxySqlConfigLoader.BypassPathPatternsMetadataKey, out var rawPatterns) ||
            Util.IsEmpty(rawPatterns))
        {
            profiler.Stop();
            var protectedDecision = RouteAuthPolicyDecision.Protected(routeConfig.RouteId);
            _logger.Trace(profiler.StopLog("No bypass path patterns configured on protected route. Input: {@Input}, Output: {@Output}"), inputParams, protectedDecision);
            return protectedDecision;
        }

        var compiledPatterns = GetOrCompilePatterns(rawPatterns!);
        foreach (var entry in compiledPatterns)
        {
            try
            {
                if (entry.Regex.IsMatch(requestPath))
                {
                    profiler.Stop();
                    var patternDecision = RouteAuthPolicyDecision.BypassPattern(routeConfig.RouteId, entry.Pattern);
                    _logger.Debug(profiler.StopLog("Request path matched route bypass pattern. Input: {@Input}, Output: {@Output}"), inputParams, patternDecision);
                    return patternDecision;
                }
            }
            catch (RegexMatchTimeoutException ex)
            {
                _logger.Warn(
                    ex,
                    "[SSO_ROUTE_PATTERN_TIMEOUT] Regex match timed out for route {RouteId}, pattern {Pattern}, path {Path}; treating as non-match.",
                    routeConfig.RouteId,
                    entry.Pattern,
                    requestPath);
            }
        }

        profiler.Stop();
        var defaultProtected = RouteAuthPolicyDecision.Protected(routeConfig.RouteId);
        _logger.Trace(profiler.StopLog("Request path did not match any bypass pattern. Input: {@Input}, Output: {@Output}"), inputParams, defaultProtected);
        return defaultProtected;
    }

    /// <summary>
    /// 驗證多行免驗證路徑 Regex 樣式清單（每行一筆）。
    /// </summary>
    public IReadOnlyList<string> ValidatePatterns(string? rawPatterns)
    {
        var profiler = new Profiler(nameof(RouteAuthPolicyService));
        var inputParams = new { Method = nameof(ValidatePatterns), HasPatterns = !Util.IsEmpty(rawPatterns) };
        _logger.Trace(profiler.StartLog("Validating route bypass path patterns. Input: {@Input}"), inputParams);

        var errors = new List<string>();
        if (Util.IsEmpty(rawPatterns))
        {
            profiler.Stop();
            _logger.Trace(profiler.StopLog("No bypass path patterns to validate. Input: {@Input}, OutputCount: 0"), inputParams);
            return errors;
        }

        var lines = rawPatterns!.Split(new[] { '\r', '\n' }, StringSplitOptions.None);
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (Util.IsEmpty(trimmed))
            {
                continue;
            }

            try
            {
                _ = new Regex(trimmed, ValidationRegexOptions, RegexMatchTimeout);
            }
            catch (ArgumentException ex)
            {
                errors.Add($"第 {i + 1} 行 Regex 語法錯誤（{trimmed}）：{ex.Message}");
            }
        }

        profiler.Stop();
        _logger.Debug(profiler.StopLog("Validated route bypass path patterns. Input: {@Input}, ErrorCount: {ErrorCount}"), inputParams, errors.Count);
        return errors;
    }

    private IReadOnlyList<(string Pattern, Regex Regex)> GetOrCompilePatterns(string rawPatterns)
    {
        if (_patternCache.TryGetValue(rawPatterns, out var cached))
        {
            return cached;
        }

        var compiled = new List<(string Pattern, Regex Regex)>();
        var lines = rawPatterns.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var pattern = rawLine.Trim();
            if (Util.IsEmpty(pattern))
            {
                continue;
            }

            try
            {
                var regex = new Regex(pattern, CompiledRegexOptions, RegexMatchTimeout);
                compiled.Add((pattern, regex));
            }
            catch (ArgumentException ex)
            {
                _logger.Error(
                    ex,
                    "[SSO_ROUTE_PATTERN_INVALID] Invalid bypass regex pattern skipped (fail-closed): {Pattern}",
                    pattern);
            }
        }

        if (_patternCache.Count >= MaxPatternCacheEntries)
        {
            _patternCache.Clear();
        }

        _patternCache.TryAdd(rawPatterns, compiled);
        return compiled;
    }
}
