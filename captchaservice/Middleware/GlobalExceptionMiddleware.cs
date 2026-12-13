using System.Text.Json;
using captchaservice.Core;
using gd.Core;
using gd.Util;
using NLog;

namespace captchaservice.Middleware;

/// <summary>
/// 全域例外處理中介軟體：統一將 GDException 與未預期例外轉換為標準 ResponseEntity 與對應 HTTP 狀態碼。
/// </summary>
public sealed class GlobalExceptionMiddleware
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly RequestDelegate _next;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public GlobalExceptionMiddleware(RequestDelegate next)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var profiler = new Profiler(nameof(GlobalExceptionMiddleware));
        try
        {
            await _next(context);
        }
        catch (RateLimitExceededException rateEx)
        {
            profiler.Stop();
            _logger.Warn(rateEx, "[CAPTCHA_RATE_LIMITED] Request rejected with 429 on {Path}, retryAfter={RetryAfter}s.", context.Request.Path, rateEx.RetryAfterSeconds);
            await WriteErrorResponseAsync(
                context,
                StatusCodes.Status429TooManyRequests,
                rateEx.ErrorCode ?? CaptchaExCode.RateLimitExceeded.Code,
                rateEx.Message,
                profiler.ExecutionTime,
                rateEx.RetryAfterSeconds);
        }
        catch (GDException gdEx)
        {
            profiler.Stop();
            var statusCode = MapStatusCode(gdEx.ErrorCode);
            var code = StringUtil.IsNullOrWhiteSpace(gdEx.ErrorCode) ? GDExCode.InternalServerError.Code : gdEx.ErrorCode!;
            var message = StringUtil.IsNullOrWhiteSpace(gdEx.Message) ? GDExCode.InternalServerError.Message : gdEx.Message;

            if (statusCode >= 500)
            {
                _logger.Error(gdEx, "[CAPTCHA_SERVICE_ERROR] GDException {ErrorCode} on {Path}.", code, context.Request.Path);
            }
            else
            {
                _logger.Warn(gdEx, "[CAPTCHA_CLIENT_ERROR] GDException {ErrorCode} on {Path}.", code, context.Request.Path);
            }

            await WriteErrorResponseAsync(context, statusCode, code, message, profiler.ExecutionTime);
        }
        catch (Exception ex)
        {
            profiler.Stop();
            _logger.Error(ex, "[CAPTCHA_GLOBAL_CRASH] Unhandled exception on {Path}.", context.Request.Path);
            await WriteErrorResponseAsync(
                context,
                StatusCodes.Status500InternalServerError,
                GDExCode.UnknownError.Code,
                GDExCode.UnknownError.Message,
                profiler.ExecutionTime);
        }
    }

    private static int MapStatusCode(string? errorCode)
    {
        if (string.Equals(errorCode, CaptchaExCode.InvalidAppId.Code, StringComparison.Ordinal) ||
            string.Equals(errorCode, CaptchaExCode.InvalidScene.Code, StringComparison.Ordinal) ||
            string.Equals(errorCode, CaptchaExCode.InvalidRequestPayload.Code, StringComparison.Ordinal) ||
            string.Equals(errorCode, GDExCode.InvalidInput.Code, StringComparison.Ordinal) ||
            string.Equals(errorCode, GDExCode.BadRequest.Code, StringComparison.Ordinal))
        {
            return StatusCodes.Status400BadRequest;
        }

        if (string.Equals(errorCode, CaptchaExCode.MissingOrInvalidApiKey.Code, StringComparison.Ordinal) ||
            string.Equals(errorCode, GDExCode.Unauthorized.Code, StringComparison.Ordinal))
        {
            return StatusCodes.Status401Unauthorized;
        }

        if (string.Equals(errorCode, CaptchaExCode.AppIdMismatch.Code, StringComparison.Ordinal) ||
            string.Equals(errorCode, GDExCode.Forbidden.Code, StringComparison.Ordinal))
        {
            return StatusCodes.Status403Forbidden;
        }

        if (string.Equals(errorCode, CaptchaExCode.RateLimitExceeded.Code, StringComparison.Ordinal))
        {
            return StatusCodes.Status429TooManyRequests;
        }

        if (string.Equals(errorCode, CaptchaExCode.RedisUnavailable.Code, StringComparison.Ordinal) ||
            string.Equals(errorCode, GDExCode.ServiceUnavailable.Code, StringComparison.Ordinal))
        {
            return StatusCodes.Status503ServiceUnavailable;
        }

        return StatusCodes.Status500InternalServerError;
    }

    private static async Task WriteErrorResponseAsync(
        HttpContext context,
        int statusCode,
        string code,
        string message,
        double execTime,
        int? retryAfterSeconds = null)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        if (retryAfterSeconds.HasValue)
        {
            context.Response.Headers["Retry-After"] = retryAfterSeconds.Value.ToString();
        }

        var entity = new ResponseEntity(null, code, message, execTime);
        await context.Response.WriteAsync(JsonSerializer.Serialize(entity, JsonOptions));
    }
}
