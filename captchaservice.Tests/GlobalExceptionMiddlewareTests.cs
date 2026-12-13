using System.Text.Json;
using captchaservice.Core;
using captchaservice.Middleware;
using gd.Core;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace captchaservice.Tests;

public sealed class GlobalExceptionMiddlewareTests
{
    [Fact]
    public async Task TC18_RateLimitExceededException_Returns429WithRetryAfterAndResponseEntity()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var middleware = new GlobalExceptionMiddleware(_ => throw new RateLimitExceededException(37));

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status429TooManyRequests, context.Response.StatusCode);
        Assert.Equal("37", context.Response.Headers["Retry-After"].ToString());

        context.Response.Body.Position = 0;
        using var doc = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(CaptchaExCode.RateLimitExceeded.Code, doc.RootElement.GetProperty("header").GetProperty("code").GetString());
    }

    [Fact]
    public async Task TC18_UnhandledException_Returns500WithUnknownErrorAndNoStackTrace()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var middleware = new GlobalExceptionMiddleware(_ => throw new InvalidOperationException("Sensitive internal stack details"));

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        var rawJson = await reader.ReadToEndAsync();
        Assert.DoesNotContain("Sensitive internal stack details", rawJson, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(rawJson);
        Assert.Equal(GDExCode.UnknownError.Code, doc.RootElement.GetProperty("header").GetProperty("code").GetString());
    }
}
