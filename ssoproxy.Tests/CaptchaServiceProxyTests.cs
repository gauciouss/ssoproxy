using System.Net;
using System.Text;
using System.Text.Json;
using gd.Core;
using Microsoft.Extensions.Configuration;
using ssoproxy.Core;
using ssoproxy.Proxy;
using Xunit;

namespace ssoproxy.Tests;

public sealed class CaptchaServiceProxyTests
{
    private static IConfiguration BuildConfiguration(
        string? baseUrl = "http://sso-poc-captcha:8080",
        string? apiKey = "test-api-key-ssoproxy-0000000000000000",
        string? appId = "ssoproxy",
        string? scene = "login")
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CaptchaService:InternalBaseUrl"] = baseUrl,
                ["CaptchaService:ApiKey"] = apiKey,
                ["CaptchaService:AppId"] = appId,
                ["CaptchaService:Scene"] = scene,
                ["CaptchaService:TimeoutSeconds"] = "3"
            })
            .Build();
    }

    [Fact]
    public async Task TC20_VerifyAsync_ValidResponse_SendsApiKeyAndEnvelopeAndReturnsTrue()
    {
        HttpRequestMessage? capturedRequest = null;
        string? capturedBody = null;

        var handler = new DelegateHttpMessageHandler(async (req, ct) =>
        {
            capturedRequest = req;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"header":{"code":"00-000","message":"成功","execTime":2.5},"body":{"verified":true}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var proxy = new CaptchaServiceProxy(new SingleHandlerHttpClientFactory(handler), BuildConfiguration());

        var verified = await proxy.VerifyAsync("0123456789abcdef0123456789abcdef", "7K9P");

        Assert.True(verified);
        Assert.NotNull(capturedRequest);
        Assert.Equal("http://sso-poc-captcha:8080/internal/v1/challenges/verify", capturedRequest!.RequestUri!.ToString());
        Assert.True(capturedRequest.Headers.TryGetValues("X-Api-Key", out var headerValues));
        Assert.Equal("test-api-key-ssoproxy-0000000000000000", headerValues!.Single());

        using var doc = JsonDocument.Parse(capturedBody!);
        var body = doc.RootElement.GetProperty("body");
        Assert.Equal("ssoproxy", body.GetProperty("appId").GetString());
        Assert.Equal("login", body.GetProperty("scene").GetString());
        Assert.Equal("0123456789abcdef0123456789abcdef", body.GetProperty("captchaId").GetString());
        Assert.Equal("7K9P", body.GetProperty("userInput").GetString());
    }

    [Fact]
    public async Task TC21_VerifyAsync_Cap004VerificationFailed_ReturnsFalseWithoutThrowing()
    {
        var handler = new DelegateHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"header":{"code":"CAP-004","message":"圖形驗證碼無效或已過期","execTime":1.8},"body":{"verified":false}}""",
                Encoding.UTF8,
                "application/json")
        }));

        var proxy = new CaptchaServiceProxy(new SingleHandlerHttpClientFactory(handler), BuildConfiguration());

        var verified = await proxy.VerifyAsync("0123456789abcdef0123456789abcdef", "WRONG");

        Assert.False(verified);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task TC22_VerifyAsync_NonSuccessHttpStatus_ThrowsCaptchaServiceUnavailableWithoutRetry(HttpStatusCode statusCode)
    {
        var callCount = 0;
        var handler = new DelegateHttpMessageHandler((_, _) =>
        {
            callCount++;
            return Task.FromResult(new HttpResponseMessage(statusCode));
        });

        var proxy = new CaptchaServiceProxy(new SingleHandlerHttpClientFactory(handler), BuildConfiguration());

        var ex = await Assert.ThrowsAsync<GDException>(() =>
            proxy.VerifyAsync("0123456789abcdef0123456789abcdef", "7K9P"));

        Assert.Equal(SsoProxyCode.CaptchaServiceUnavailable.Code, ex.ErrorCode);
        Assert.Equal(1, callCount);
    }

    [Fact]
    public async Task TC22_VerifyAsync_TimeoutOrMalformedJson_ThrowsCaptchaServiceUnavailableWithoutRetry()
    {
        var timeoutCalls = 0;
        var timeoutHandler = new DelegateHttpMessageHandler((_, _) =>
        {
            timeoutCalls++;
            throw new TaskCanceledException("Simulated timeout");
        });

        var timeoutProxy = new CaptchaServiceProxy(new SingleHandlerHttpClientFactory(timeoutHandler), BuildConfiguration());
        var timeoutEx = await Assert.ThrowsAsync<GDException>(() =>
            timeoutProxy.VerifyAsync("0123456789abcdef0123456789abcdef", "7K9P"));
        Assert.Equal(SsoProxyCode.CaptchaServiceUnavailable.Code, timeoutEx.ErrorCode);
        Assert.Equal(1, timeoutCalls);

        var malformedHandler = new DelegateHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{not-valid-json", Encoding.UTF8, "application/json")
        }));

        var malformedProxy = new CaptchaServiceProxy(new SingleHandlerHttpClientFactory(malformedHandler), BuildConfiguration());
        var malformedEx = await Assert.ThrowsAsync<GDException>(() =>
            malformedProxy.VerifyAsync("0123456789abcdef0123456789abcdef", "7K9P"));
        Assert.Equal(SsoProxyCode.CaptchaServiceUnavailable.Code, malformedEx.ErrorCode);
    }

    private sealed class SingleHandlerHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public SingleHandlerHttpClientFactory(HttpMessageHandler handler)
        {
            _handler = handler;
        }

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class DelegateHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public DelegateHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _handler(request, cancellationToken);
    }
}
