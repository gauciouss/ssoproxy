using captchaservice.Core;
using captchaservice.Filters;
using captchaservice.Services;
using gd.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace captchaservice.Tests;

public sealed class ApiKeyAuthFilterTests
{
    private static AppRegistryService CreateRegistry()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CaptchaService:Apps:0:AppId"] = "ssoproxy",
                ["CaptchaService:Apps:0:Enabled"] = "true",
                ["CaptchaService:Apps:0:ApiKey"] = "test-api-key-ssoproxy-0000000000000000",
                ["CaptchaService:Apps:0:DefaultScene"] = "login",
                ["CaptchaService:Apps:0:AllowedScenes:0"] = "login",
                ["CaptchaService:Apps:1:AppId"] = "disabledapp",
                ["CaptchaService:Apps:1:Enabled"] = "false",
                ["CaptchaService:Apps:1:ApiKey"] = "test-api-key-disabled-000000000000000",
                ["CaptchaService:Apps:1:DefaultScene"] = "login",
                ["CaptchaService:Apps:1:AllowedScenes:0"] = "login"
            })
            .Build();

        return new AppRegistryService(config);
    }

    private static ActionExecutingContext CreateContext(string? apiKey)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/internal/v1/challenges/verify";
        if (apiKey is not null)
        {
            httpContext.Request.Headers[ApiKeyAuthFilter.ApiKeyHeaderName] = apiKey;
        }

        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        return new ActionExecutingContext(actionContext, [], new Dictionary<string, object?>(), controller: new object());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-key")]
    public async Task TC13_MissingOrInvalidApiKey_ThrowsMissingOrInvalidApiKey(string? apiKey)
    {
        var filter = new ApiKeyAuthFilter(CreateRegistry());
        var context = CreateContext(apiKey);
        var nextCalled = false;

        var ex = await Assert.ThrowsAsync<GDException>(() =>
            filter.OnActionExecutionAsync(context, () =>
            {
                nextCalled = true;
                return Task.FromResult<ActionExecutedContext>(null!);
            }));

        Assert.Equal(CaptchaExCode.MissingOrInvalidApiKey.Code, ex.ErrorCode);
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task TC13_DisabledAppApiKey_ThrowsAppIdMismatch()
    {
        var filter = new ApiKeyAuthFilter(CreateRegistry());
        var context = CreateContext("test-api-key-disabled-000000000000000");

        var ex = await Assert.ThrowsAsync<GDException>(() =>
            filter.OnActionExecutionAsync(context, () => Task.FromResult<ActionExecutedContext>(null!)));

        Assert.Equal(CaptchaExCode.AppIdMismatch.Code, ex.ErrorCode);
    }

    [Fact]
    public async Task TC13_ValidApiKey_SetsAuthenticatedAppIdAndContinues()
    {
        var filter = new ApiKeyAuthFilter(CreateRegistry());
        var context = CreateContext("test-api-key-ssoproxy-0000000000000000");
        var nextCalled = false;

        await filter.OnActionExecutionAsync(context, () =>
        {
            nextCalled = true;
            return Task.FromResult<ActionExecutedContext>(null!);
        });

        Assert.True(nextCalled);
        Assert.Equal("ssoproxy", context.HttpContext.Items[ApiKeyAuthFilter.AuthenticatedAppIdItemKey]);
    }
}
