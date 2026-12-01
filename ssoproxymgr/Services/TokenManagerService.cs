using System.Net.Http.Headers;
using System.Text.Json;
using gd.Core;
using gd.Util;
using NLog;
using ssoproxymgr.Models;

namespace ssoproxymgr.Services;

public interface ITokenManagerService
{
    Task<OnlineTokenPageResult> GetOnlineIdnosAsync(
        string? idnoKeyword = null,
        int page = 1,
        int pageSize = 100,
        CancellationToken ct = default);

    Task<RevokeIdnoTokensResult> RevokeByIdnoAsync(string idno, CancellationToken ct = default);

    Task<RevokeSingleTokenResult> RevokeTokenAsync(string token, CancellationToken ct = default);
}

public sealed class TokenManagerService : ITokenManagerService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IConfiguration _configuration;
    private readonly HttpClient _httpClient;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public TokenManagerService(
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory,
        IHttpContextAccessor httpContextAccessor)
    {
        _configuration = configuration;
        _httpClient = httpClientFactory.CreateClient();
        _httpContextAccessor = httpContextAccessor;
    }

    public async Task<OnlineTokenPageResult> GetOnlineIdnosAsync(
        string? idnoKeyword = null,
        int page = 1,
        int pageSize = 100,
        CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(TokenManagerService));
        var normalizedPage = page < 1 ? 1 : page;
        var normalizedPageSize = pageSize < 1 ? 100 : Math.Min(pageSize, 200);
        var trimmedKeyword = Util.IsEmpty(idnoKeyword) ? null : idnoKeyword!.Trim();
        var inputParams = new
        {
            Method = nameof(GetOnlineIdnosAsync),
            IdnoKeyword = trimmedKeyword,
            Page = normalizedPage,
            PageSize = normalizedPageSize
        };
        _logger.Trace(profiler.StartLog("Fetching online tokens from ssoproxy. Input: {@Input}"), inputParams);

        try
        {
            var baseUrl = GetSsoproxyBaseUrl();
            var queryParts = new List<string>
            {
                $"page={normalizedPage}",
                $"pageSize={normalizedPageSize}"
            };
            if (!Util.IsEmpty(trimmedKeyword))
            {
                queryParts.Add($"idno={Uri.EscapeDataString(trimmedKeyword!)}");
            }

            var requestUrl = $"{baseUrl}/api/Mgr/tokens?{string.Join("&", queryParts)}";
            using var request = CreateAuthorizedRequest(HttpMethod.Get, requestUrl);
            using var response = await _httpClient.SendAsync(request, ct);

            var data = await ReadResponseBodyAsync<OnlineTokenPageResult>(response, ct);
            var result = data ?? new OnlineTokenPageResult
            {
                Page = normalizedPage,
                PageSize = normalizedPageSize
            };

            _logger.Info(
                profiler.StopLog("Fetched online tokens from ssoproxy. Input: {@Input}, OutputCount: {Count}, TotalCount: {TotalCount}"),
                inputParams,
                result.Items.Count,
                result.TotalCount);
            return result;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to fetch online tokens. Input: {@Input}"), inputParams);
            throw;
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.Error(ex, profiler.StopLog("Timeout fetching online tokens. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.Timeout, ex);
        }
        catch (HttpRequestException ex)
        {
            _logger.Error(ex, profiler.StopLog("HTTP error fetching online tokens. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.ServiceUnavailable, ex);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Unexpected error fetching online tokens. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }

    /// <summary>
    /// 透過ID註銷所有的 token
    /// </summary>
    /// <param name="idno"></param>
    /// <param name="ct"></param>
    /// <returns></returns>
    public async Task<RevokeIdnoTokensResult> RevokeByIdnoAsync(string idno, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(TokenManagerService));
        var inputParams = new { Method = nameof(RevokeByIdnoAsync), Idno = idno };
        _logger.Trace(profiler.StartLog("Revoking tokens by idno via ssoproxy. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(idno))
            {
                throw new GDException(GDExCode.InvalidInput);
            }

            var baseUrl = GetSsoproxyBaseUrl();
            var requestUrl = $"{baseUrl}/api/Mgr/tokens/revoke-idno";
            using var request = CreateAuthorizedRequest(HttpMethod.Post, requestUrl);
            request.Content = JsonContent.Create(new RevokeIdnoRequest { Idno = idno.Trim() });

            using var response = await _httpClient.SendAsync(request, ct);
            var result = await ReadResponseBodyAsync<RevokeIdnoTokensResult>(response, ct)
                ?? new RevokeIdnoTokensResult { Idno = idno.Trim(), RevokedCount = 0, RevokedAtUtc = DateTimeOffset.UtcNow };

            _logger.Info(profiler.StopLog("Revoked tokens by idno via ssoproxy. Input: {@Input}, Output: {@Output}"), inputParams, result);
            return result;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to revoke tokens by idno. Input: {@Input}"), inputParams);
            throw;
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.Error(ex, profiler.StopLog("Timeout revoking tokens by idno. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.Timeout, ex);
        }
        catch (HttpRequestException ex)
        {
            _logger.Error(ex, profiler.StopLog("HTTP error revoking tokens by idno. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.ServiceUnavailable, ex);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Unexpected error revoking tokens by idno. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }

    /// <summary>
    /// 註銷單一 token
    /// </summary>
    /// <param name="token"></param>
    /// <param name="ct"></param>
    /// <returns></returns>
    public async Task<RevokeSingleTokenResult> RevokeTokenAsync(string token, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(TokenManagerService));
        var inputParams = new { Method = nameof(RevokeTokenAsync), Token = token };
        _logger.Trace(profiler.StartLog("Revoking single token via ssoproxy. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(token))
            {
                throw new GDException(GDExCode.InvalidInput);
            }

            var baseUrl = GetSsoproxyBaseUrl();
            var requestUrl = $"{baseUrl}/api/Mgr/tokens/revoke-token";
            using var request = CreateAuthorizedRequest(HttpMethod.Post, requestUrl);
            request.Content = JsonContent.Create(new RevokeTokenRequest { Token = token.Trim() });

            using var response = await _httpClient.SendAsync(request, ct);
            var result = await ReadResponseBodyAsync<RevokeSingleTokenResult>(response, ct)
                ?? new RevokeSingleTokenResult { Revoked = false, RevokedAtUtc = DateTimeOffset.UtcNow };

            _logger.Info(profiler.StopLog("Revoked single token via ssoproxy. Input: {@Input}, Output: {@Output}"), inputParams, result);
            return result;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to revoke single token. Input: {@Input}"), inputParams);
            throw;
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.Error(ex, profiler.StopLog("Timeout revoking single token. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.Timeout, ex);
        }
        catch (HttpRequestException ex)
        {
            _logger.Error(ex, profiler.StopLog("HTTP error revoking single token. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.ServiceUnavailable, ex);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Unexpected error revoking single token. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }

    private string GetSsoproxyBaseUrl()
    {
        var url = _configuration["SsoproxyApiBaseUrl"];
        return (Util.IsEmpty(url) ? "http://localhost:5000" : url!).TrimEnd('/');
    }

    private HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        var httpContext = _httpContextAccessor.HttpContext;
        var sessionToken = httpContext?.Session.GetLoginUser()?.SsoproxyAccessToken;
        var proxyToken = !Util.IsEmpty(sessionToken)
            ? sessionToken
            : httpContext?.User?.FindFirst("SsoproxyAccessToken")?.Value;

        if (!Util.IsEmpty(proxyToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", proxyToken);
        }

        return request;
    }

    private static async Task<T?> ReadResponseBodyAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        var rawContent = await response.Content.ReadAsStringAsync(ct);

        if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400)
        {
            throw new GDException("SSO Proxy 驗證憑證已失效，請重新登入管理介面。", GDExCode.Unauthorized.Code);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new GDException($"呼叫 SSO Proxy API 失敗（HTTP {(int)response.StatusCode}）：{rawContent}", GDExCode.ServiceUnavailable.Code);
        }

        if (Util.IsEmpty(rawContent))
        {
            return default;
        }

        if (rawContent.TrimStart().StartsWith("<", StringComparison.Ordinal))
        {
            throw new GDException("SSO Proxy 驗證憑證已失效，請重新登入管理介面。", GDExCode.Unauthorized.Code);
        }

        var envelope = JsonSerializer.Deserialize<SsoproxyResponseEnvelope<T>>(rawContent, JsonOptions);
        if (envelope?.Header is null)
        {
            throw new GDException(GDExCode.UnexpectedDataFormat);
        }

        if (!string.Equals(envelope.Header.Code, GDExCode.Success.Code, StringComparison.Ordinal))
        {
            var message = Util.IsEmpty(envelope.Header.Message)
                ? $"SSO Proxy 回傳錯誤（{envelope.Header.Code}）"
                : envelope.Header.Message;
            throw new GDException(message, envelope.Header.Code);
        }

        return envelope.Body;
    }

    private sealed class SsoproxyResponseEnvelope<T>
    {
        public T? Body { get; set; }

        public SsoproxyResponseHeader? Header { get; set; }
    }

    private sealed class SsoproxyResponseHeader
    {
        public string Code { get; set; } = string.Empty;

        public string Message { get; set; } = string.Empty;

        public double ExecTime { get; set; }
    }
}
