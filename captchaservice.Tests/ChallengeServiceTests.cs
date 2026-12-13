using captchaservice.Core;
using captchaservice.Models;
using captchaservice.Repository.Redis;
using captchaservice.Services;
using gd.Core;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace captchaservice.Tests;

public sealed class ChallengeServiceTests
{
    private static IConfiguration BuildConfiguration()
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CaptchaService:RateLimit:WindowSeconds"] = "60",
                ["CaptchaService:RateLimit:IpLimitPerWindow"] = "30",
                ["CaptchaService:Apps:0:AppId"] = "ssoproxy",
                ["CaptchaService:Apps:0:Enabled"] = "true",
                ["CaptchaService:Apps:0:ApiKey"] = "test-api-key-ssoproxy-0000000000000000",
                ["CaptchaService:Apps:0:DefaultScene"] = "login",
                ["CaptchaService:Apps:0:AllowedScenes:0"] = "login",
                ["CaptchaService:Apps:0:AllowedScenes:1"] = "register",
                ["CaptchaService:Apps:0:ChallengeType"] = "Alphanumeric",
                ["CaptchaService:Apps:0:CodeLength"] = "4",
                ["CaptchaService:Apps:0:ExpirySeconds"] = "180",
                ["CaptchaService:Apps:0:AppLimitPerWindow"] = "300",
                ["CaptchaService:Apps:1:AppId"] = "mathapp",
                ["CaptchaService:Apps:1:Enabled"] = "true",
                ["CaptchaService:Apps:1:ApiKey"] = "test-api-key-mathapp-0000000000000000",
                ["CaptchaService:Apps:1:DefaultScene"] = "checkout",
                ["CaptchaService:Apps:1:AllowedScenes:0"] = "checkout",
                ["CaptchaService:Apps:1:ChallengeType"] = "Math",
                ["CaptchaService:Apps:1:CodeLength"] = "4",
                ["CaptchaService:Apps:1:ExpirySeconds"] = "120",
                ["CaptchaService:Apps:1:AppLimitPerWindow"] = "100",
                ["CaptchaService:Apps:2:AppId"] = "disabledapp",
                ["CaptchaService:Apps:2:Enabled"] = "false",
                ["CaptchaService:Apps:2:ApiKey"] = "test-api-key-disabled-000000000000000",
                ["CaptchaService:Apps:2:DefaultScene"] = "login",
                ["CaptchaService:Apps:2:AllowedScenes:0"] = "login"
            })
            .Build();
    }

    private static (ChallengeService Service, InMemoryChallengeRepository Repo, StubContentGenerator Generator, CaptchaImageRenderer Renderer) CreateSut(
        ChallengeContent? fixedContent = null,
        IChallengeRepository? customRepo = null)
    {
        var registry = new AppRegistryService(BuildConfiguration());
        var rateLimit = new AllowAllRateLimitService();
        var generator = new StubContentGenerator(fixedContent);
        var renderer = new CaptchaImageRenderer();
        var repo = customRepo as InMemoryChallengeRepository ?? new InMemoryChallengeRepository();

        var service = new ChallengeService(
            registry,
            rateLimit,
            generator,
            renderer,
            customRepo ?? repo);

        return (service, repo, generator, renderer);
    }

    [Fact]
    public async Task TC01_GenerateAsync_ValidAppAndScene_ReturnsChallengeAndStoresHashedAnswer()
    {
        var (service, repo, _, _) = CreateSut(new ChallengeContent(ChallengeType.Alphanumeric, "7K9P", "7K9P"));

        var result = await service.GenerateAsync(new GenerateChallengeRequest { AppId = "ssoproxy", Scene = "login" }, "203.0.113.10");

        Assert.Equal(32, result.CaptchaId.Length);
        Assert.Matches("^[0-9a-f]{32}$", result.CaptchaId);
        Assert.StartsWith("data:image/png;base64,", result.ImageDataUrl, StringComparison.Ordinal);
        Assert.Equal(180, result.ExpiresInSeconds);
        Assert.Equal("Alphanumeric", result.ChallengeType);

        var expectedKey = $"captcha:challenge:ssoproxy:login:{result.CaptchaId}";
        Assert.True(repo.ContainsKey(expectedKey));
        var storedValue = repo.Peek(expectedKey);
        Assert.NotNull(storedValue);
        Assert.DoesNotContain("7K9P", storedValue!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(64, storedValue!.Length);
    }

    [Fact]
    public async Task TC02_GenerateAsync_NullScene_UsesDefaultScene()
    {
        var (service, repo, _, _) = CreateSut(new ChallengeContent(ChallengeType.Alphanumeric, "ABCD", "ABCD"));

        var result = await service.GenerateAsync(new GenerateChallengeRequest { AppId = "ssoproxy", Scene = null }, "203.0.113.10");

        var expectedKey = $"captcha:challenge:ssoproxy:login:{result.CaptchaId}";
        Assert.True(repo.ContainsKey(expectedKey));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown-app")]
    [InlineData("disabledapp")]
    public async Task TC03_GenerateAsync_InvalidOrDisabledAppId_ThrowsInvalidAppIdWithoutWritingCache(string? appId)
    {
        var (service, repo, _, _) = CreateSut();

        var ex = await Assert.ThrowsAsync<GDException>(() =>
            service.GenerateAsync(new GenerateChallengeRequest { AppId = appId, Scene = "login" }, "203.0.113.10"));

        Assert.Equal(CaptchaExCode.InvalidAppId.Code, ex.ErrorCode);
        Assert.Equal(0, repo.WriteCount);
    }

    [Fact]
    public async Task TC04_GenerateAsync_DisallowedScene_ThrowsInvalidSceneWithoutWritingCache()
    {
        var (service, repo, _, _) = CreateSut();

        var ex = await Assert.ThrowsAsync<GDException>(() =>
            service.GenerateAsync(new GenerateChallengeRequest { AppId = "ssoproxy", Scene = "admin-reset" }, "203.0.113.10"));

        Assert.Equal(CaptchaExCode.InvalidScene.Code, ex.ErrorCode);
        Assert.Equal(0, repo.WriteCount);
    }

    [Fact]
    public async Task TC08_VerifyAsync_CorrectInputNormalized_PassesOnceAndRejectsReplay()
    {
        var (service, _, _, _) = CreateSut(new ChallengeContent(ChallengeType.Alphanumeric, "7K9P", "7K9P"));
        var generated = await service.GenerateAsync(new GenerateChallengeRequest { AppId = "ssoproxy", Scene = "login" }, "203.0.113.10");

        var first = await service.VerifyAsync(
            new VerifyChallengeRequest
            {
                AppId = "ssoproxy",
                Scene = "login",
                CaptchaId = generated.CaptchaId,
                UserInput = "  7k9p  "
            },
            "ssoproxy");

        var replay = await service.VerifyAsync(
            new VerifyChallengeRequest
            {
                AppId = "ssoproxy",
                Scene = "login",
                CaptchaId = generated.CaptchaId,
                UserInput = "7K9P"
            },
            "ssoproxy");

        Assert.True(first.Verified);
        Assert.False(replay.Verified);
    }

    [Fact]
    public async Task TC09_VerifyAsync_WrongAnswerConsumesChallengeImmediately()
    {
        var (service, _, _, _) = CreateSut(new ChallengeContent(ChallengeType.Alphanumeric, "7K9P", "7K9P"));
        var generated = await service.GenerateAsync(new GenerateChallengeRequest { AppId = "ssoproxy", Scene = "login" }, "203.0.113.10");

        var wrong = await service.VerifyAsync(
            new VerifyChallengeRequest
            {
                AppId = "ssoproxy",
                Scene = "login",
                CaptchaId = generated.CaptchaId,
                UserInput = "ZZZZ"
            },
            "ssoproxy");

        var subsequentCorrect = await service.VerifyAsync(
            new VerifyChallengeRequest
            {
                AppId = "ssoproxy",
                Scene = "login",
                CaptchaId = generated.CaptchaId,
                UserInput = "7K9P"
            },
            "ssoproxy");

        Assert.False(wrong.Verified);
        Assert.False(subsequentCorrect.Verified);
    }

    [Fact]
    public async Task TC10_VerifyAsync_CrossSceneAndCrossApp_AreStrictlyIsolated()
    {
        var (service, repo, _, _) = CreateSut(new ChallengeContent(ChallengeType.Alphanumeric, "7K9P", "7K9P"));
        var generated = await service.GenerateAsync(new GenerateChallengeRequest { AppId = "ssoproxy", Scene = "login" }, "203.0.113.10");

        var crossScene = await service.VerifyAsync(
            new VerifyChallengeRequest
            {
                AppId = "ssoproxy",
                Scene = "register",
                CaptchaId = generated.CaptchaId,
                UserInput = "7K9P"
            },
            "ssoproxy");

        var crossApp = await service.VerifyAsync(
            new VerifyChallengeRequest
            {
                AppId = "mathapp",
                Scene = "checkout",
                CaptchaId = generated.CaptchaId,
                UserInput = "7K9P"
            },
            "mathapp");

        Assert.False(crossScene.Verified);
        Assert.False(crossApp.Verified);
        // 原挑戰不應被跨情境或跨系統查詢消耗
        Assert.True(repo.ContainsKey($"captcha:challenge:ssoproxy:login:{generated.CaptchaId}"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("../etc/passwd")]
    [InlineData("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public async Task TC11_VerifyAsync_InvalidCaptchaIdFormat_ReturnsFalseWithoutRedisCall(string? invalidId)
    {
        var (service, repo, _, _) = CreateSut();

        var result = await service.VerifyAsync(
            new VerifyChallengeRequest
            {
                AppId = "ssoproxy",
                Scene = "login",
                CaptchaId = invalidId,
                UserInput = "7K9P"
            },
            "ssoproxy");

        Assert.False(result.Verified);
        Assert.Equal(0, repo.GetDeleteCount);
    }

    [Fact]
    public async Task TC12_VerifyAsync_MathChallenge_ValidatesNumericAnswerAndRejectsNonNumeric()
    {
        var (service, _, _, _) = CreateSut(new ChallengeContent(ChallengeType.Math, "12-5=?", "7"));
        var validChallenge = await service.GenerateAsync(new GenerateChallengeRequest { AppId = "mathapp", Scene = "checkout" }, "203.0.113.10");

        var passResult = await service.VerifyAsync(
            new VerifyChallengeRequest
            {
                AppId = "mathapp",
                Scene = "checkout",
                CaptchaId = validChallenge.CaptchaId,
                UserInput = " 7 "
            },
            "mathapp");
        Assert.True(passResult.Verified);

        var badInputChallenge = await service.GenerateAsync(new GenerateChallengeRequest { AppId = "mathapp", Scene = "checkout" }, "203.0.113.10");
        var nonNumericResult = await service.VerifyAsync(
            new VerifyChallengeRequest
            {
                AppId = "mathapp",
                Scene = "checkout",
                CaptchaId = badInputChallenge.CaptchaId,
                UserInput = "seven"
            },
            "mathapp");
        Assert.False(nonNumericResult.Verified);
    }

    [Fact]
    public async Task TC14_VerifyAsync_AppIdMismatch_ThrowsAppIdMismatchWithoutRedisAccess()
    {
        var (service, repo, _, _) = CreateSut();

        var ex = await Assert.ThrowsAsync<GDException>(() =>
            service.VerifyAsync(
                new VerifyChallengeRequest
                {
                    AppId = "mathapp",
                    Scene = "checkout",
                    CaptchaId = "0123456789abcdef0123456789abcdef",
                    UserInput = "12"
                },
                authenticatedAppId: "ssoproxy"));

        Assert.Equal(CaptchaExCode.AppIdMismatch.Code, ex.ErrorCode);
        Assert.Equal(0, repo.GetDeleteCount);
    }

    [Fact]
    public async Task TC17_RedisUnavailable_GenerateAndVerifyThrowRedisUnavailable()
    {
        var throwingRepo = new ThrowingChallengeRepository();
        var (service, _, _, _) = CreateSut(customRepo: throwingRepo);

        var genEx = await Assert.ThrowsAsync<GDException>(() =>
            service.GenerateAsync(new GenerateChallengeRequest { AppId = "ssoproxy", Scene = "login" }, "203.0.113.10"));
        Assert.Equal(CaptchaExCode.RedisUnavailable.Code, genEx.ErrorCode);

        var verifyEx = await Assert.ThrowsAsync<GDException>(() =>
            service.VerifyAsync(
                new VerifyChallengeRequest
                {
                    AppId = "ssoproxy",
                    Scene = "login",
                    CaptchaId = "0123456789abcdef0123456789abcdef",
                    UserInput = "7K9P"
                },
                "ssoproxy"));
        Assert.Equal(CaptchaExCode.RedisUnavailable.Code, verifyEx.ErrorCode);
    }

    private sealed class AllowAllRateLimitService : IRateLimitService
    {
        public Task EnsureWithinLimitAsync(string clientIp, string normalizedAppId, CaptchaAppConfig appConfig, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class StubContentGenerator : IChallengeContentGenerator
    {
        private readonly ChallengeContent? _fixedContent;
        private readonly ChallengeContentGenerator _real = new();

        public StubContentGenerator(ChallengeContent? fixedContent)
        {
            _fixedContent = fixedContent;
        }

        public ChallengeContent Generate(ChallengeType challengeType, int codeLength)
            => _fixedContent ?? _real.Generate(challengeType, codeLength);
    }

    private sealed class InMemoryChallengeRepository : IChallengeRepository
    {
        private readonly Dictionary<string, string> _store = new(StringComparer.Ordinal);

        public int WriteCount { get; private set; }
        public int GetDeleteCount { get; private set; }

        public bool ContainsKey(string key) => _store.ContainsKey(key);

        public string? Peek(string key) => _store.TryGetValue(key, out var val) ? val : null;

        public Task StoreAnswerHashAsync(string key, string answerHashHex, TimeSpan expiry, CancellationToken ct = default)
        {
            WriteCount++;
            _store[key] = answerHashHex;
            return Task.CompletedTask;
        }

        public Task<string?> GetAndDeleteAnswerHashAsync(string key, CancellationToken ct = default)
        {
            GetDeleteCount++;
            if (_store.TryGetValue(key, out var val))
            {
                _store.Remove(key);
                return Task.FromResult<string?>(val);
            }

            return Task.FromResult<string?>(null);
        }
    }

    private sealed class ThrowingChallengeRepository : IChallengeRepository
    {
        public Task StoreAnswerHashAsync(string key, string answerHashHex, TimeSpan expiry, CancellationToken ct = default)
            => throw new GDException(CaptchaExCode.RedisUnavailable);

        public Task<string?> GetAndDeleteAnswerHashAsync(string key, CancellationToken ct = default)
            => throw new GDException(CaptchaExCode.RedisUnavailable);
    }
}
