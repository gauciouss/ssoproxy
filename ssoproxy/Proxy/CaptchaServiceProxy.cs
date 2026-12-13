using System.Net.Http.Json;
using System.Text.Json;
using gd.Core;
using gd.Util;
using NLog;
using ssoproxy.Core;

namespace ssoproxy.Proxy;

/// <summary>
/// 透過 IHttpClientFactory 呼叫獨立圖形驗證碼服務內部驗證端點（無重試、逾時即 Fail-Closed）。
/// </summary>
public sealed class CaptchaServiceProxy : ICaptchaServiceProxy
{
    public const string HttpClientName = "CaptchaService";
    private const string InternalVerifyPath = "/internal/v1/challenges/verify";
    //private const string SuccessCode = "00-000";
    private const string VerificationFailedCode = "CAP-004";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public CaptchaServiceProxy(IHttpClientFactory httpClientFactory, IConfiguration configuration)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
    }

    public async Task<bool> VerifyAsync(string captchaId, string userInput, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(CaptchaServiceProxy));
        _logger.Trace(profiler.StartLog("VerifyAsync captchaId={CaptchaId}"), captchaId);

        var baseUrl = _configuration["CaptchaService:InternalBaseUrl"];
        var apiKey = _configuration["CaptchaService:ApiKey"];
        var appId = _configuration["CaptchaService:AppId"];
        var scene = _configuration["CaptchaService:Scene"];

        if (StringUtil.IsNullOrWhiteSpace(baseUrl) ||
            StringUtil.IsNullOrWhiteSpace(apiKey) ||
            StringUtil.IsNullOrWhiteSpace(appId))
        {
            _logger.Error(profiler.StopLog("[SSO_CAPTCHA_PROXY_ERROR] CaptchaService configuration (InternalBaseUrl/ApiKey/AppId) is incomplete."));
            throw new GDException(SsoProxyCode.CaptchaServiceUnavailable);
        }

        var normalizedBaseUrl = baseUrl!.Trim().TrimEnd('/');
        var requestUri = $"{normalizedBaseUrl}{InternalVerifyPath}";

        var payload = new
        {
            header = new { },
            body = new
            {
                appId = appId!.Trim(),
                scene = StringUtil.IsNullOrWhiteSpace(scene) ? "login" : scene!.Trim(),
                captchaId,
                userInput
            }
        };

        try
        {
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Post, requestUri)
            {
                Content = JsonContent.Create(payload, options: JsonOptions)
            };
            request.Headers.Add("X-Api-Key", apiKey!.Trim());

            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.Error(
                    profiler.StopLog("[SSO_CAPTCHA_PROXY_ERROR] CaptchaService returned non-success status={StatusCode} for captchaId={CaptchaId}."),
                    (int)response.StatusCode,
                    captchaId);
                throw new GDException(SsoProxyCode.CaptchaServiceUnavailable);
            }

            var responseContent = await response.Content.ReadAsStringAsync(ct);
            var envelope = JsonSerializer.Deserialize<CaptchaVerifyResponseEnvelope>(responseContent, JsonOptions);
            if (envelope?.Header is null || envelope.Body is null)
            {
                _logger.Error(profiler.StopLog("[SSO_CAPTCHA_PROXY_ERROR] CaptchaService returned malformed ResponseEntity for captchaId={CaptchaId}."), captchaId);
                throw new GDException(SsoProxyCode.CaptchaServiceUnavailable);
            }

            if (string.Equals(envelope.Header.Code, gd.Core.GDExCode.Success.Code, StringComparison.Ordinal) && envelope.Body.Verified)
            {
                _logger.Info(profiler.StopLog("[SSO_CAPTCHA_VERIFY_OK] Captcha verified via standalone service. captchaId={CaptchaId}"), captchaId);
                return true;
            }

            if (string.Equals(envelope.Header.Code, VerificationFailedCode, StringComparison.Ordinal) && !envelope.Body.Verified)
            {
                _logger.Info(profiler.StopLog("[SSO_CAPTCHA_VERIFY_FAIL] Captcha rejected by standalone service. captchaId={CaptchaId}"), captchaId);
                return false;
            }

            _logger.Error(
                profiler.StopLog("[SSO_CAPTCHA_PROXY_ERROR] Unexpected response code={Code} verified={Verified} for captchaId={CaptchaId}."),
                envelope.Header.Code,
                envelope.Body.Verified,
                captchaId);
            throw new GDException(SsoProxyCode.CaptchaServiceUnavailable);
        }
        catch (GDException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("[SSO_CAPTCHA_PROXY_ERROR] Failed calling standalone CaptchaService for captchaId={CaptchaId}."), captchaId);
            throw new GDException(SsoProxyCode.CaptchaServiceUnavailable, ex);
        }
    }

    private sealed class CaptchaVerifyResponseEnvelope
    {
        public CaptchaResponseHeader? Header { get; set; }
        public CaptchaVerifyResponseBody? Body { get; set; }
    }

    private sealed class CaptchaResponseHeader
    {
        public string? Code { get; set; }
        public string? Message { get; set; }
    }

    private sealed class CaptchaVerifyResponseBody
    {
        public bool Verified { get; set; }
    }
}
