using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using gd.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using ssoproxy.Controllers;
using ssoproxy.Core;
using ssoproxy.Models;
using ssoproxy.Repository.Redis;
using ssoproxy.Services.Auth;
using Xunit;

namespace ssoproxy.Tests;

public class CaptchaServiceTests
{
    private static IConfiguration BuildConfiguration(int codeLength = 4, int expirySeconds = 180)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Captcha:CodeLength"] = codeLength.ToString(),
                ["Captcha:ExpirySeconds"] = expirySeconds.ToString()
            })
            .Build();
    }

    [Fact]
    public async Task GenerateAsync_ProducesValidPngWithValidChunksCrcAndNonUniformPixels()
    {
        var redis = new FakeCaptchaRedisDatabase();
        var service = new CaptchaService(redis, BuildConfiguration());

        var challenge = await service.GenerateAsync();

        Assert.Equal(32, challenge.CaptchaId.Length);
        Assert.StartsWith("data:image/png;base64,", challenge.ImageDataUrl, StringComparison.Ordinal);
        Assert.Equal(180, challenge.ExpiresInSeconds);

        var png = challenge.PngBytes;
        byte[] expectedSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.True(png.Length > 32);
        Assert.Equal(expectedSignature, png[..8]);

        var offset = 8;
        var hasIhdr = false;
        var hasIdat = false;
        var hasIend = false;
        using var idatCompressed = new MemoryStream();

        while (offset < png.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            offset += 4;

            var typeSpan = png.AsSpan(offset, 4);
            var chunkType = Encoding.ASCII.GetString(typeSpan);
            offset += 4;

            var dataSpan = png.AsSpan(offset, length);
            offset += length;

            var actualCrc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            offset += 4;

            var expectedCrc = ComputeCrc32(typeSpan, dataSpan);
            Assert.Equal(expectedCrc, actualCrc);

            if (chunkType == "IHDR")
            {
                hasIhdr = true;
                Assert.Equal(13, length);
                Assert.Equal((uint)CaptchaPngRenderer.ImageWidth, BinaryPrimitives.ReadUInt32BigEndian(dataSpan[..4]));
                Assert.Equal((uint)CaptchaPngRenderer.ImageHeight, BinaryPrimitives.ReadUInt32BigEndian(dataSpan[4..8]));
                Assert.Equal(8, dataSpan[8]); // bit depth
                Assert.Equal(2, dataSpan[9]); // RGB
            }
            else if (chunkType == "IDAT")
            {
                hasIdat = true;
                idatCompressed.Write(dataSpan);
            }
            else if (chunkType == "IEND")
            {
                hasIend = true;
                Assert.Equal(0, length);
            }
        }

        Assert.Equal(png.Length, offset);
        Assert.True(hasIhdr && hasIdat && hasIend);

        idatCompressed.Position = 0;
        using var zlib = new ZLibStream(idatCompressed, CompressionMode.Decompress);
        using var decompressed = new MemoryStream();
        zlib.CopyTo(decompressed);

        var rawBytes = decompressed.ToArray();
        var expectedRawLength = (1 + CaptchaPngRenderer.ImageWidth * 3) * CaptchaPngRenderer.ImageHeight;
        Assert.Equal(expectedRawLength, rawBytes.Length);

        var firstR = rawBytes[1];
        var firstG = rawBytes[2];
        var firstB = rawBytes[3];
        var hasDifferentPixel = false;
        for (var y = 0; y < CaptchaPngRenderer.ImageHeight && !hasDifferentPixel; y++)
        {
            var rowStart = y * (1 + CaptchaPngRenderer.ImageWidth * 3) + 1;
            for (var x = 0; x < CaptchaPngRenderer.ImageWidth; x++)
            {
                var p = rowStart + x * 3;
                if (rawBytes[p] != firstR || rawBytes[p + 1] != firstG || rawBytes[p + 2] != firstB)
                {
                    hasDifferentPixel = true;
                    break;
                }
            }
        }

        Assert.True(hasDifferentPixel);
    }

    [Fact]
    public async Task GenerateWithCode_StoresSaltedSha256HashInRedisWithConfiguredTtl()
    {
        var redis = new FakeCaptchaRedisDatabase();
        var service = new CaptchaService(redis, BuildConfiguration(codeLength: 4, expirySeconds: 180));

        var (challenge, code) = await service.GenerateWithCodeForTestAsync();
        var redisKey = $"{CaptchaService.CaptchaRedisKeyPrefix}{challenge.CaptchaId}";

        Assert.True(redis.TryGetEntry(redisKey, out var storedValue, out var expiry));
        Assert.NotNull(storedValue);
        Assert.DoesNotContain(code, storedValue!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(64, storedValue!.Length);
        Assert.Equal(TimeSpan.FromSeconds(180), expiry);
    }

    [Fact]
    public async Task ValidateAsync_CorrectInputCaseInsensitiveWithWhitespace_ReturnsTrueAndConsumesChallenge()
    {
        var redis = new FakeCaptchaRedisDatabase();
        var service = new CaptchaService(redis, BuildConfiguration());

        var (challenge, code) = await service.GenerateWithCodeForTestAsync();

        var firstAttempt = await service.ValidateAsync(challenge.CaptchaId, $"  {code.ToLowerInvariant()}  ");
        var replayAttempt = await service.ValidateAsync(challenge.CaptchaId, code);

        Assert.True(firstAttempt);
        Assert.False(replayAttempt);
    }

    [Fact]
    public async Task ValidateAsync_WrongInput_ReturnsFalseAndConsumesChallengeImmediately()
    {
        var redis = new FakeCaptchaRedisDatabase();
        var service = new CaptchaService(redis, BuildConfiguration());

        var (challenge, code) = await service.GenerateWithCodeForTestAsync();
        var wrongCode = code == "AAAA" ? "BBBB" : "AAAA";

        var wrongAttempt = await service.ValidateAsync(challenge.CaptchaId, wrongCode);
        var subsequentCorrectAttempt = await service.ValidateAsync(challenge.CaptchaId, code);

        Assert.False(wrongAttempt);
        Assert.False(subsequentCorrectAttempt);
    }

    [Fact]
    public async Task ValidateAsync_WhenExpiredOrMissing_ReturnsFalse()
    {
        var redis = new FakeCaptchaRedisDatabase();
        var service = new CaptchaService(redis, BuildConfiguration());

        var (challenge, code) = await service.GenerateWithCodeForTestAsync();
        redis.ExpireKey($"{CaptchaService.CaptchaRedisKeyPrefix}{challenge.CaptchaId}");

        Assert.False(await service.ValidateAsync(challenge.CaptchaId, code));
        Assert.False(await service.ValidateAsync("0123456789abcdef0123456789abcdef", "ABCD"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../foo")]
    [InlineData("ssoproxy:tokens:active_idnos")]
    [InlineData("0123456789abcdef0123456789abcdeg")]
    [InlineData("0123456789abcdef")]
    public async Task ValidateAsync_InvalidCaptchaId_ReturnsFalseWithoutTouchingRedis(string? invalidId)
    {
        var redis = new FakeCaptchaRedisDatabase();
        var service = new CaptchaService(redis, BuildConfiguration());

        var result = await service.ValidateAsync(invalidId, "ABCD");

        Assert.False(result);
        Assert.Equal(0, redis.GetDeleteCallCount);
    }

    [Fact]
    public async Task GenerateAndValidate_WhenRedisThrows_ThrowsGdExceptionRedisConnectionError()
    {
        var redis = new FakeCaptchaRedisDatabase { ThrowOnOperation = true };
        var service = new CaptchaService(redis, BuildConfiguration());

        var genEx = await Assert.ThrowsAsync<GDException>(() => service.GenerateAsync());
        Assert.Equal(SsoProxyCode.RedisConnectionError.Code, genEx.ErrorCode);

        var valEx = await Assert.ThrowsAsync<GDException>(() =>
            service.ValidateAsync("0123456789abcdef0123456789abcdef", "ABCD"));
        Assert.Equal(SsoProxyCode.RedisConnectionError.Code, valEx.ErrorCode);
    }

    [Fact]
    public void PathValidatorService_AllowsCaptchaRefreshEndpoint()
    {
        var validator = new PathValidatorService(BuildConfiguration());

        Assert.True(validator.IsBypassable("/Home/Captcha"));
        Assert.True(validator.IsBypassable("/home/captcha"));
    }

    [Fact]
    public async Task HomeController_SsoLoginAndCaptchaEndpoints_ProvideServerChallenge()
    {
        var redis = new FakeCaptchaRedisDatabase();
        var captchaService = new CaptchaService(redis, BuildConfiguration());
        var loginService = new FakeLoginService();
        var controller = CreateHomeController(captchaService, loginService);

        var loginViewResult = Assert.IsType<ViewResult>(await controller.SsoLogin("/dashboard"));
        Assert.NotNull(loginViewResult.ViewData["CaptchaId"]);
        var imageDataUrl = Assert.IsType<string>(loginViewResult.ViewData["CaptchaImageDataUrl"]);
        Assert.StartsWith("data:image/png;base64,", imageDataUrl, StringComparison.Ordinal);

        var captchaResult = Assert.IsType<OkObjectResult>(await controller.Captcha());
        Assert.NotNull(captchaResult.Value);
    }

    [Fact]
    public async Task HomeController_SubmitSsoLogin_RejectsInvalidOrReplayedCaptchaWithoutCallingLoginService()
    {
        var redis = new FakeCaptchaRedisDatabase();
        var captchaService = new CaptchaService(redis, BuildConfiguration());
        var loginService = new FakeLoginService();
        var controller = CreateHomeController(captchaService, loginService);

        var (challenge, code) = await captchaService.GenerateWithCodeForTestAsync();
        var wrongCode = code == "AAAA" ? "BBBB" : "AAAA";

        var invalidResult = Assert.IsType<RedirectToActionResult>(
            await controller.SubmitSsoLogin("Y789000130", "0000", challenge.CaptchaId, wrongCode, "/app"));

        Assert.Equal("SsoLogin", invalidResult.ActionName);
        Assert.Equal(0, loginService.CallCount);
        Assert.NotNull(controller.TempData["ErrorMessage"]);

        // 同一 captchaId 已被消耗，即使再用正確驗證碼重送也必須被拒絕
        var replayResult = Assert.IsType<RedirectToActionResult>(
            await controller.SubmitSsoLogin("Y789000130", "0000", challenge.CaptchaId, code, "/app"));

        Assert.Equal("SsoLogin", replayResult.ActionName);
        Assert.Equal(0, loginService.CallCount);
    }

    [Fact]
    public async Task HomeController_SubmitSsoLogin_ValidCaptcha_AuthenticatesAndSetsCookie()
    {
        var redis = new FakeCaptchaRedisDatabase();
        var captchaService = new CaptchaService(redis, BuildConfiguration());
        var loginService = new FakeLoginService();
        var controller = CreateHomeController(captchaService, loginService);

        var (challenge, code) = await captchaService.GenerateWithCodeForTestAsync();

        var result = Assert.IsType<RedirectResult>(
            await controller.SubmitSsoLogin("Y789000130", "0000", challenge.CaptchaId, code, "/app"));

        Assert.Equal("/app", result.Url);
        Assert.Equal(1, loginService.CallCount);
        Assert.True(controller.Response.Headers.SetCookie.ToString().Contains("sso_token=", StringComparison.Ordinal));
    }

    private static HomeController CreateHomeController(ICaptchaService captchaService, ILoginService loginService)
    {
        var httpContext = new DefaultHttpContext();
        var config = BuildConfiguration();
        var controller = new HomeController(
            loginService,
            config,
            new StubTokenService(),
            new StubWebHostEnvironment(),
            captchaService)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider())
        };

        return controller;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> typeBytes, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in typeBytes)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }

        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private sealed class FakeCaptchaRedisDatabase : IRedisDatabase
    {
        private readonly Dictionary<string, (string Value, TimeSpan? Expiry, bool Expired)> _store = new(StringComparer.Ordinal);

        public bool ThrowOnOperation { get; set; }
        public int GetDeleteCallCount { get; private set; }

        public bool TryGetEntry(string key, out string? value, out TimeSpan? expiry)
        {
            if (_store.TryGetValue(key, out var entry) && !entry.Expired)
            {
                value = entry.Value;
                expiry = entry.Expiry;
                return true;
            }

            value = null;
            expiry = null;
            return false;
        }

        public void ExpireKey(string key)
        {
            if (_store.TryGetValue(key, out var entry))
            {
                _store[key] = (entry.Value, entry.Expiry, true);
            }
        }

        public Task<string?> GetStringAsync(string key)
        {
            if (ThrowOnOperation)
            {
                throw new InvalidOperationException("Simulated Redis error.");
            }

            if (_store.TryGetValue(key, out var entry) && !entry.Expired)
            {
                return Task.FromResult<string?>(entry.Value);
            }

            return Task.FromResult<string?>(null);
        }

        public Task<string?> GetDeleteStringAsync(string key)
        {
            GetDeleteCallCount++;
            if (ThrowOnOperation)
            {
                throw new InvalidOperationException("Simulated Redis error.");
            }

            if (_store.Remove(key, out var entry) && !entry.Expired)
            {
                return Task.FromResult<string?>(entry.Value);
            }

            return Task.FromResult<string?>(null);
        }

        public Task SetStringAsync(string key, string value, TimeSpan? expiry = null)
        {
            if (ThrowOnOperation)
            {
                throw new InvalidOperationException("Simulated Redis error.");
            }

            _store[key] = (value, expiry, false);
            return Task.CompletedTask;
        }

        public Task<bool> RemoveAsync(string key) => Task.FromResult(_store.Remove(key));
        public Task<TimeSpan?> GetTimeToLiveAsync(string key) => Task.FromResult<TimeSpan?>(null);
        public Task<bool> KeyExistsAsync(string key) => Task.FromResult(_store.ContainsKey(key));
        public Task SetAddAsync(string key, string value, TimeSpan? expiry = null) => Task.CompletedTask;
        public Task<bool> SetRemoveAsync(string key, string value) => Task.FromResult(false);
        public Task<string[]> SetMembersAsync(string key) => Task.FromResult(Array.Empty<string>());
        public Task SortedSetAddAsync(string key, string member, double score) => Task.CompletedTask;
        public Task<double?> SortedSetScoreAsync(string key, string member) => Task.FromResult<double?>(null);
        public Task<bool> SortedSetRemoveAsync(string key, string member) => Task.FromResult(false);
        public Task<long> SortedSetRemoveRangeByScoreAsync(string key, double start, double stop) => Task.FromResult(0L);
        public Task<string[]> SortedSetRangeByScoreDescendingAsync(string key, double minScore = double.NegativeInfinity, double maxScore = double.PositiveInfinity)
            => Task.FromResult(Array.Empty<string>());
    }

    private sealed class FakeLoginService : ILoginService
    {
        public int CallCount { get; private set; }

        public Task<LoginResult> AuthenticateAsync(string idno, string password)
        {
            CallCount++;
            return Task.FromResult(new LoginResult
            {
                Success = true,
                Token = "test.jwe.token.value.tag",
                Idno = idno,
                ExpiresInMinutes = 30
            });
        }
    }

    private sealed class StubTokenService : ITokenService
    {
        public Task<string?> ValidateTokenAsync(string? authHeader) => Task.FromResult<string?>(null);
        public bool CheckJWEToken(string token) => false;
        public Task AddTokenAsync(string token, string userJson, TimeSpan? expiry = null) => Task.CompletedTask;
        public Task<bool> RemoveTokenAsync(string token) => Task.FromResult(true);
        public string GenerateJweToken(params string[] idno) => string.Empty;
        public Task<OnlineTokenPageResult> GetOnlineIdnosAsync(string? idnoKeyword = null, int page = 1, int pageSize = 100)
            => Task.FromResult(new OnlineTokenPageResult());
        public Task<RevokeIdnoTokensResult> RevokeTokensByIdnoAsync(string idno)
            => Task.FromResult(new RevokeIdnoTokensResult());
        public Task<RevokeSingleTokenResult> RevokeSingleTokenAsync(string token)
            => Task.FromResult(new RevokeSingleTokenResult());
    }

    private sealed class StubWebHostEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "ssoproxy";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = "Production";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context)
            => new Dictionary<string, object>();

        public void SaveTempData(HttpContext context, IDictionary<string, object> values)
        {
        }
    }
}
