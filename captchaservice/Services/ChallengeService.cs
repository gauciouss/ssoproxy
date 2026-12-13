using System.Security.Cryptography;
using System.Text;
using captchaservice.Core;
using captchaservice.Models;
using captchaservice.Repository.Redis;
using gd.Core;
using gd.Util;
using NLog;

namespace captchaservice.Services;

public sealed class ChallengeService : IChallengeService
{
    public const string ChallengeRedisKeyPrefix = "captcha:challenge:";
    private const int CaptchaIdHexLength = 32;
    private const int MinExpirySeconds = 30;
    private const int MaxExpirySeconds = 600;

    private readonly IAppRegistryService _appRegistryService;
    private readonly IRateLimitService _rateLimitService;
    private readonly IChallengeContentGenerator _contentGenerator;
    private readonly ICaptchaImageRenderer _imageRenderer;
    private readonly IChallengeRepository _challengeRepository;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public ChallengeService(
        IAppRegistryService appRegistryService,
        IRateLimitService rateLimitService,
        IChallengeContentGenerator contentGenerator,
        ICaptchaImageRenderer imageRenderer,
        IChallengeRepository challengeRepository)
    {
        _appRegistryService = appRegistryService ?? throw new ArgumentNullException(nameof(appRegistryService));
        _rateLimitService = rateLimitService ?? throw new ArgumentNullException(nameof(rateLimitService));
        _contentGenerator = contentGenerator ?? throw new ArgumentNullException(nameof(contentGenerator));
        _imageRenderer = imageRenderer ?? throw new ArgumentNullException(nameof(imageRenderer));
        _challengeRepository = challengeRepository ?? throw new ArgumentNullException(nameof(challengeRepository));
    }

    public async Task<GenerateChallengeResponse> GenerateAsync(
        GenerateChallengeRequest request,
        string clientIp,
        CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(ChallengeService));
        _logger.Trace(profiler.StartLog("GenerateAsync appId={AppId}, scene={Scene}, clientIp={ClientIp}"), request?.AppId, request?.Scene, clientIp);

        try
        {
            if (request is null)
            {
                throw new GDException(CaptchaExCode.InvalidRequestPayload);
            }

            var resolved = _appRegistryService.ResolveAppAndScene(request.AppId, request.Scene);
            await _rateLimitService.EnsureWithinLimitAsync(clientIp, resolved.NormalizedAppId, resolved.AppConfig, ct);

            var content = _contentGenerator.Generate(resolved.AppConfig.ChallengeType, resolved.AppConfig.CodeLength);
            var captchaId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            var expirySeconds = Math.Clamp(resolved.AppConfig.ExpirySeconds, MinExpirySeconds, MaxExpirySeconds);

            var answerHashHex = Convert.ToHexString(ComputeAnswerHashBytes(
                resolved.NormalizedAppId,
                resolved.NormalizedScene,
                captchaId,
                content.NormalizedAnswer));

            var redisKey = BuildChallengeKey(resolved.NormalizedAppId, resolved.NormalizedScene, captchaId);
            await _challengeRepository.StoreAnswerHashAsync(redisKey, answerHashHex, TimeSpan.FromSeconds(expirySeconds), ct);

            var pngBytes = _imageRenderer.Render(content.DisplayText);
            var response = new GenerateChallengeResponse
            {
                CaptchaId = captchaId,
                ImageDataUrl = $"data:image/png;base64,{Convert.ToBase64String(pngBytes)}",
                ExpiresInSeconds = expirySeconds,
                ChallengeType = content.ChallengeType.ToString()
            };

            _logger.Info(
                profiler.StopLog("[CAPTCHA_GEN_OK] appId={AppId}, scene={Scene}, captchaId={CaptchaId}, challengeType={ChallengeType}, expiresInSeconds={ExpiresInSeconds}, clientIp={ClientIp}"),
                resolved.NormalizedAppId,
                resolved.NormalizedScene,
                captchaId,
                response.ChallengeType,
                expirySeconds,
                clientIp);

            return response;
        }
        catch (GDException ex)
        {
            _logger.Warn(ex, profiler.StopLog("[CAPTCHA_GEN_REJECTED] appId={AppId}, scene={Scene}, code={ErrorCode}"), request?.AppId, request?.Scene, ex.ErrorCode);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("[CAPTCHA_GLOBAL_CRASH] Unexpected error generating challenge. appId={AppId}"), request?.AppId);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }

    public async Task<VerifyChallengeResponse> VerifyAsync(
        VerifyChallengeRequest request,
        string authenticatedAppId,
        CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(ChallengeService));
        _logger.Trace(
            profiler.StartLog("VerifyAsync appId={AppId}, scene={Scene}, captchaId={CaptchaId}, authenticatedAppId={AuthenticatedAppId}"),
            request?.AppId,
            request?.Scene,
            request?.CaptchaId,
            authenticatedAppId);

        try
        {
            if (request is null)
            {
                throw new GDException(CaptchaExCode.InvalidRequestPayload);
            }

            if (StringUtil.IsNullOrWhiteSpace(authenticatedAppId) || StringUtil.IsNullOrWhiteSpace(request.AppId))
            {
                throw new GDException(CaptchaExCode.AppIdMismatch);
            }

            var requestedAppId = AppRegistryService.NormalizeIdentifier(request.AppId!);
            var normalizedAuthAppId = AppRegistryService.NormalizeIdentifier(authenticatedAppId);
            if (!string.Equals(requestedAppId, normalizedAuthAppId, StringComparison.Ordinal))
            {
                _logger.Warn(
                    profiler.StopLog("[CAPTCHA_AUTH_FAIL] AppId mismatch. authenticatedAppId={AuthenticatedAppId}, requestedAppId={RequestedAppId}"),
                    normalizedAuthAppId,
                    requestedAppId);
                throw new GDException(CaptchaExCode.AppIdMismatch);
            }

            var resolved = _appRegistryService.ResolveAppAndScene(request.AppId, request.Scene);

            if (!IsValidCaptchaId(request.CaptchaId))
            {
                _logger.Info(
                    profiler.StopLog("[CAPTCHA_VERIFY_FAIL] Invalid captchaId format. appId={AppId}, scene={Scene}"),
                    resolved.NormalizedAppId,
                    resolved.NormalizedScene);
                return new VerifyChallengeResponse { Verified = false };
            }

            var normalizedCaptchaId = request.CaptchaId!.Trim().ToLowerInvariant();
            var redisKey = BuildChallengeKey(resolved.NormalizedAppId, resolved.NormalizedScene, normalizedCaptchaId);

            // 原子讀取並立即刪除，無論答案對錯或空白都不可再次嘗試，防止重放與暴力猜測
            var storedHashHex = await _challengeRepository.GetAndDeleteAnswerHashAsync(redisKey, ct);
            if (StringUtil.IsNullOrWhiteSpace(storedHashHex) || StringUtil.IsNullOrWhiteSpace(request.UserInput))
            {
                _logger.Info(
                    profiler.StopLog("[CAPTCHA_VERIFY_FAIL] Challenge missing/expired or empty input. appId={AppId}, scene={Scene}, captchaId={CaptchaId}"),
                    resolved.NormalizedAppId,
                    resolved.NormalizedScene,
                    normalizedCaptchaId);
                return new VerifyChallengeResponse { Verified = false };
            }

            byte[] storedHashBytes;
            try
            {
                storedHashBytes = Convert.FromHexString(storedHashHex!.Trim());
            }
            catch (FormatException)
            {
                _logger.Warn(
                    profiler.StopLog("[CAPTCHA_VERIFY_FAIL] Corrupted hash format in cache. appId={AppId}, scene={Scene}, captchaId={CaptchaId}"),
                    resolved.NormalizedAppId,
                    resolved.NormalizedScene,
                    normalizedCaptchaId);
                return new VerifyChallengeResponse { Verified = false };
            }

            var normalizedInput = NormalizeUserInput(request.UserInput!, resolved.AppConfig.ChallengeType);
            if (StringUtil.IsNullOrWhiteSpace(normalizedInput))
            {
                _logger.Info(
                    profiler.StopLog("[CAPTCHA_VERIFY_FAIL] Input failed type normalization. appId={AppId}, scene={Scene}, captchaId={CaptchaId}"),
                    resolved.NormalizedAppId,
                    resolved.NormalizedScene,
                    normalizedCaptchaId);
                return new VerifyChallengeResponse { Verified = false };
            }

            var candidateHashBytes = ComputeAnswerHashBytes(
                resolved.NormalizedAppId,
                resolved.NormalizedScene,
                normalizedCaptchaId,
                normalizedInput!);

            var verified = candidateHashBytes.Length == storedHashBytes.Length &&
                           CryptographicOperations.FixedTimeEquals(candidateHashBytes, storedHashBytes);

            if (verified)
            {
                _logger.Info(
                    profiler.StopLog("[CAPTCHA_VERIFY_OK] appId={AppId}, scene={Scene}, captchaId={CaptchaId}"),
                    resolved.NormalizedAppId,
                    resolved.NormalizedScene,
                    normalizedCaptchaId);
            }
            else
            {
                _logger.Info(
                    profiler.StopLog("[CAPTCHA_VERIFY_FAIL] Answer mismatch. appId={AppId}, scene={Scene}, captchaId={CaptchaId}"),
                    resolved.NormalizedAppId,
                    resolved.NormalizedScene,
                    normalizedCaptchaId);
            }

            return new VerifyChallengeResponse { Verified = verified };
        }
        catch (GDException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("[CAPTCHA_GLOBAL_CRASH] Unexpected error verifying challenge. appId={AppId}"), request?.AppId);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }

    internal static string BuildChallengeKey(string normalizedAppId, string normalizedScene, string normalizedCaptchaId)
        => $"{ChallengeRedisKeyPrefix}{normalizedAppId}:{normalizedScene}:{normalizedCaptchaId}";

    internal static byte[] ComputeAnswerHashBytes(
        string normalizedAppId,
        string normalizedScene,
        string normalizedCaptchaId,
        string normalizedAnswer)
        => SHA256.HashData(Encoding.UTF8.GetBytes($"{normalizedAppId}:{normalizedScene}:{normalizedCaptchaId}:{normalizedAnswer}"));

    private static string? NormalizeUserInput(string userInput, ChallengeType challengeType)
    {
        var trimmed = userInput.Trim();
        if (StringUtil.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        if (challengeType == ChallengeType.Math)
        {
            foreach (var ch in trimmed)
            {
                if (ch < '0' || ch > '9')
                {
                    return null;
                }
            }

            return trimmed;
        }

        return trimmed.ToUpperInvariant();
    }

    private static bool IsValidCaptchaId(string? captchaId)
    {
        if (StringUtil.IsNullOrWhiteSpace(captchaId))
        {
            return false;
        }

        var trimmed = captchaId!.Trim();
        if (trimmed.Length != CaptchaIdHexLength)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            var isHex = (ch >= '0' && ch <= '9') ||
                        (ch >= 'a' && ch <= 'f') ||
                        (ch >= 'A' && ch <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }
}
