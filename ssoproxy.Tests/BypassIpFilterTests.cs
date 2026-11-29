using System.Net;
using gd.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using ssoproxy.Controllers;
using ssoproxy.Filters;
using Xunit;

namespace ssoproxy.Tests;

public class BypassIpFilterTests
{
    private static ActionExecutingContext CreateContext(string? remoteIp, string? forwardedFor = null)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/Mgr/tokens";
        if (!string.IsNullOrWhiteSpace(remoteIp))
        {
            httpContext.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
        }

        if (!string.IsNullOrWhiteSpace(forwardedFor))
        {
            httpContext.Request.Headers["X-Forwarded-For"] = forwardedFor;
        }

        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        return new ActionExecutingContext(
            actionContext,
            new List<IFilterMetadata>(),
            new Dictionary<string, object?>(),
            controller: new object());
    }

    private static IConfiguration CreateConfiguration(string? bypassIp)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BypassIP"] = bypassIp
            })
            .Build();
    }

    [Fact]
    public async Task OnActionExecutionAsync_WhenClientIpIsInBypassIp_AllowsExecution()
    {
        var filter = new BypassIpFilter(CreateConfiguration("127.0.0.1, 172.31.254.8"));
        var context = CreateContext("172.31.254.8");
        var nextCalled = false;

        await filter.OnActionExecutionAsync(context, () =>
        {
            nextCalled = true;
            return Task.FromResult(new ActionExecutedContext(context, new List<IFilterMetadata>(), context.Controller));
        });

        Assert.True(nextCalled);
        Assert.Null(context.Result);
    }

    [Fact]
    public async Task OnActionExecutionAsync_WhenClientIpIsNotInBypassIp_Returns403Forbidden()
    {
        var filter = new BypassIpFilter(CreateConfiguration("127.0.0.1,172.31.254.8"));
        var context = CreateContext("172.31.254.99");
        var nextCalled = false;

        await filter.OnActionExecutionAsync(context, () =>
        {
            nextCalled = true;
            return Task.FromResult(new ActionExecutedContext(context, new List<IFilterMetadata>(), context.Controller));
        });

        Assert.False(nextCalled);
        var objectResult = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, objectResult.StatusCode);
        var response = Assert.IsType<ResponseEntity>(objectResult.Value);
        Assert.Equal(GDExCode.Forbidden.Code, response.Header.Code);
    }

    [Fact]
    public async Task OnActionExecutionAsync_WhenClientIpIsOnlySubstringOfWhitelistEntry_Returns403Forbidden()
    {
        var filter = new BypassIpFilter(CreateConfiguration("172.31.254.81"));
        var context = CreateContext("172.31.254.8");
        var nextCalled = false;

        await filter.OnActionExecutionAsync(context, () =>
        {
            nextCalled = true;
            return Task.FromResult(new ActionExecutedContext(context, new List<IFilterMetadata>(), context.Controller));
        });

        Assert.False(nextCalled);
        var objectResult = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, objectResult.StatusCode);
    }

    [Fact]
    public async Task OnActionExecutionAsync_WhenBypassIpConfigIsEmpty_Returns403Forbidden()
    {
        var filter = new BypassIpFilter(CreateConfiguration(string.Empty));
        var context = CreateContext("127.0.0.1");
        var nextCalled = false;

        await filter.OnActionExecutionAsync(context, () =>
        {
            nextCalled = true;
            return Task.FromResult(new ActionExecutedContext(context, new List<IFilterMetadata>(), context.Controller));
        });

        Assert.False(nextCalled);
        var objectResult = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, objectResult.StatusCode);
    }

    [Fact]
    public async Task OnActionExecutionAsync_WhenForwardedForIpIsInBypassIp_AllowsExecution()
    {
        var filter = new BypassIpFilter(CreateConfiguration("172.31.254.8"));
        var context = CreateContext("10.0.0.1", forwardedFor: "172.31.254.8, 10.0.0.1");
        var nextCalled = false;

        await filter.OnActionExecutionAsync(context, () =>
        {
            nextCalled = true;
            return Task.FromResult(new ActionExecutedContext(context, new List<IFilterMetadata>(), context.Controller));
        });

        Assert.True(nextCalled);
        Assert.Null(context.Result);
    }

    [Fact]
    public void MgrController_ShouldHaveBypassIpFilterAttributeApplied()
    {
        var attributes = typeof(MgrController).GetCustomAttributes(typeof(TypeFilterAttribute), inherit: true)
            .OfType<TypeFilterAttribute>()
            .ToList();

        Assert.Contains(attributes, a => a.ImplementationType == typeof(BypassIpFilter));
    }
}
