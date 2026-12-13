using System.Net;
using captchaservice.Controllers;
using captchaservice.Models;
using captchaservice.Services;
using gd.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace captchaservice.Tests;

public sealed class ChallengeControllerTests
{
    [Fact]
    public async Task TC16_Generate_IgnoresRawSpoofedXForwardedForAndUsesRemoteIpAddress()
    {
        var recordingService = new RecordingChallengeService();
        var httpContext = new DefaultHttpContext();
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.99");
        httpContext.Request.Headers["X-Forwarded-For"] = "1.2.3.4";

        var controller = new ChallengeController(recordingService)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };

        var envelope = new ApiRequestEnvelope<GenerateChallengeRequest>
        {
            Body = new GenerateChallengeRequest { AppId = "ssoproxy", Scene = "login" }
        };

        var actionResult = await controller.Generate(envelope, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(actionResult.Result);
        var responseEntity = Assert.IsType<ResponseEntity>(okResult.Value);
        Assert.Equal(GDExCode.Success.Code, responseEntity.Header.Code);
        Assert.Equal("198.51.100.99", recordingService.CapturedClientIp);
        Assert.Contains("no-store", httpContext.Response.Headers.CacheControl.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RecordingChallengeService : IChallengeService
    {
        public string? CapturedClientIp { get; private set; }

        public Task<GenerateChallengeResponse> GenerateAsync(GenerateChallengeRequest request, string clientIp, CancellationToken ct = default)
        {
            CapturedClientIp = clientIp;
            return Task.FromResult(new GenerateChallengeResponse
            {
                CaptchaId = "0123456789abcdef0123456789abcdef",
                ImageDataUrl = "data:image/png;base64,AA==",
                ExpiresInSeconds = 180,
                ChallengeType = "Alphanumeric"
            });
        }

        public Task<VerifyChallengeResponse> VerifyAsync(VerifyChallengeRequest request, string authenticatedAppId, CancellationToken ct = default)
            => Task.FromResult(new VerifyChallengeResponse { Verified = true });
    }
}
