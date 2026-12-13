using gd.Core;
using ssoproxy.Core;
using ssoproxy.Proxy;
using ssoproxy.Services.Auth;
using Xunit;

namespace ssoproxy.Tests;

public sealed class CaptchaServiceTests
{
    [Theory]
    [InlineData(null, "7K9P")]
    [InlineData("", "7K9P")]
    [InlineData("not-a-valid-hex-id", "7K9P")]
    [InlineData("0123456789abcdef0123456789abcdef", null)]
    [InlineData("0123456789abcdef0123456789abcdef", "   ")]
    public async Task ValidateAsync_InvalidOrEmptyInputs_ReturnsFalseWithoutCallingProxy(string? captchaId, string? userInput)
    {
        var proxy = new RecordingCaptchaServiceProxy(_ => Task.FromResult(true));
        var service = new CaptchaService(proxy);

        var result = await service.ValidateAsync(captchaId, userInput);

        Assert.False(result);
        Assert.Equal(0, proxy.CallCount);
    }

    [Fact]
    public async Task ValidateAsync_ValidInputs_NormalizesAndDelegatesToProxy()
    {
        var proxy = new RecordingCaptchaServiceProxy(_ => Task.FromResult(true));
        var service = new CaptchaService(proxy);

        var result = await service.ValidateAsync("  0123456789ABCDEF0123456789abcdef  ", "  7k9p  ");

        Assert.True(result);
        Assert.Equal(1, proxy.CallCount);
        Assert.Equal("0123456789abcdef0123456789abcdef", proxy.LastCaptchaId);
        Assert.Equal("7k9p", proxy.LastUserInput);
    }

    [Fact]
    public async Task ValidateAsync_ProxyThrowsGDException_PropagatesGDException()
    {
        var proxy = new RecordingCaptchaServiceProxy(_ => throw new GDException(SsoProxyCode.CaptchaServiceUnavailable));
        var service = new CaptchaService(proxy);

        var ex = await Assert.ThrowsAsync<GDException>(() =>
            service.ValidateAsync("0123456789abcdef0123456789abcdef", "7K9P"));

        Assert.Equal(SsoProxyCode.CaptchaServiceUnavailable.Code, ex.ErrorCode);
    }

    private sealed class RecordingCaptchaServiceProxy : ICaptchaServiceProxy
    {
        private readonly Func<CancellationToken, Task<bool>> _handler;

        public int CallCount { get; private set; }
        public string? LastCaptchaId { get; private set; }
        public string? LastUserInput { get; private set; }

        public RecordingCaptchaServiceProxy(Func<CancellationToken, Task<bool>> handler)
        {
            _handler = handler;
        }

        public Task<bool> VerifyAsync(string captchaId, string userInput, CancellationToken ct = default)
        {
            CallCount++;
            LastCaptchaId = captchaId;
            LastUserInput = userInput;
            return _handler(ct);
        }
    }
}
