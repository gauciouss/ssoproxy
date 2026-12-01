using System.Text.Json;
using gd.Core;
using gd.Util;
using NLog;
using ssoproxy.Core;
using ssoproxy.Models;
using ssoproxy.Repository.Redis;

namespace ssoproxy.Services.Auth;

/// <summary>
/// 使用者登入服務，負責帳號驗證、失敗次數鎖定與 token 產生。
/// </summary>
public class LoginService : ILoginService
{
    public const string FailedAttemptsRedisKeyPrefix = "ssoproxy:auth:fail:";
    public const string LockoutRedisKeyPrefix = "ssoproxy:auth:lockout:";
    private const int DefaultMaxFailedAttempts = 5;
    private const int DefaultLockoutMinutes = 15;
    private const int DefaultFailureWindowMinutes = 15;

    private readonly int _tokenExpiryMinutes = 30;
    private readonly int _maxFailedAttempts;
    private readonly TimeSpan _lockoutDuration;
    private readonly TimeSpan _failureWindow;

    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private readonly ITokenService _tokenService;
    private readonly IRedisDatabase _redisDb;
    private readonly IConfiguration _configuration;
    private readonly string _managerUsername;
    private readonly string _managerPassword;

    public LoginService(
        ITokenService tokenService,
        IRedisDatabase redisDb,
        IConfiguration configuration)
    {
        _tokenService = tokenService ?? throw new ArgumentNullException(nameof(tokenService));
        _redisDb = redisDb ?? throw new ArgumentNullException(nameof(redisDb));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));

        _tokenExpiryMinutes = configuration.GetValue<int>("Jwe:TokenExpiryMinutes", _tokenExpiryMinutes);
        _managerUsername = configuration["ManagerAuth:Username"] ?? "admin";
        _managerPassword = configuration["ManagerAuth:Password"] ?? "admin123";

        var configuredMaxAttempts = configuration.GetValue<int?>("Security:LoginLockout:MaxFailedAttempts");
        _maxFailedAttempts = configuredMaxAttempts.HasValue && configuredMaxAttempts.Value > 0
            ? configuredMaxAttempts.Value
            : DefaultMaxFailedAttempts;

        var configuredLockoutMinutes = configuration.GetValue<int?>("Security:LoginLockout:LockoutMinutes");
        _lockoutDuration = TimeSpan.FromMinutes(
            configuredLockoutMinutes.HasValue && configuredLockoutMinutes.Value > 0
                ? configuredLockoutMinutes.Value
                : DefaultLockoutMinutes);

        var configuredFailureWindowMinutes = configuration.GetValue<int?>("Security:LoginLockout:FailureWindowMinutes");
        _failureWindow = TimeSpan.FromMinutes(
            configuredFailureWindowMinutes.HasValue && configuredFailureWindowMinutes.Value > 0
                ? configuredFailureWindowMinutes.Value
                : DefaultFailureWindowMinutes);
    }

    public async Task<LoginResult> AuthenticateAsync(string idno, string password)
    {
        var profiler = new Profiler(nameof(LoginService));
        var inputParams = new { Method = nameof(AuthenticateAsync), Idno = idno };
        _logger.Trace(profiler.StartLog("Authenticating user. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(idno) || Util.IsEmpty(password))
            {
                throw new GDException(SsoProxyCode.MissingCredentials);
            }

            var normalizedIdno = idno.Trim();
            var lockoutKey = GetLockoutRedisKey(normalizedIdno);
            if (await _redisDb.KeyExistsAsync(lockoutKey))
            {
                _logger.Warn(profiler.StopLog("[SSO_LOGIN_LOCKED] Account is temporarily locked. Input: {@Input}"), inputParams);
                throw new GDException(SsoProxyCode.AccountLocked);
            }

            // 檢查是否為模擬帳號或管理者帳號
            // TODO 之後這裡要改call中台API來檢查(trustCheck)
            var isLegacySsoUser = string.Equals(normalizedIdno, "Y789000130", StringComparison.Ordinal) &&
                                  string.Equals(password, "0000", StringComparison.Ordinal);

            var isManagerUser = string.Equals(normalizedIdno, _managerUsername, StringComparison.Ordinal) &&
                                string.Equals(password, _managerPassword, StringComparison.Ordinal);

            _logger.Debug("idno: {Idno}, isLegacySsoUser: {IsLegacySsoUser}, isManagerUser: {IsManagerUser}", normalizedIdno, isLegacySsoUser, isManagerUser);

            if (!isLegacySsoUser && !isManagerUser)
            {
                await RecordFailedLoginAttemptAsync(normalizedIdno);
                throw new GDException(SsoProxyCode.InvalidCredentials);
            }

            await ClearLoginFailureStateAsync(normalizedIdno);

            var token = _tokenService.GenerateJweToken(normalizedIdno);
            var userJson = BuildUserProfileJson(normalizedIdno);

            await _tokenService.AddTokenAsync(token, userJson, TimeSpan.FromMinutes(_tokenExpiryMinutes));

            var result = new LoginResult
            {
                Success = true,
                Token = token,
                Idno = normalizedIdno,
                ExpiresInMinutes = _tokenExpiryMinutes
            };

            _logger.Info(
                profiler.StopLog("User {Idno} authenticated successfully. ExpiresInMinutes: {ExpiresInMinutes}"),
                normalizedIdno,
                _tokenExpiryMinutes);

            return result;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Authentication failed. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Unexpected error during authentication. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }

    /// <summary>
    /// 取得使用者帳號資料
    /// </summary>
    private string BuildUserProfileJson(string idno)
    {
        var runMode = _configuration["mode"];
        if (string.Equals(runMode?.Trim(), "dev", StringComparison.OrdinalIgnoreCase))
        {
            // mode=dev：維持既有模擬使用者身分資料（Y789000130）
            /*return JsonSerializer.Serialize(
                new[]
                {
                    new
                    {
                        ID = "Y789000130",
                        Accounts = new
                        {
                            STK = new[] { new { acno = "7000307", bhno = "9228", name = "STK帳號" } },
                            OSB = new[] { new { acno = "20009103003", bhno = "9228", name = "OSB帳號" } }
                        }
                    }
                });*/
            var fakeData = _configuration.GetSection("fakeData")[idno];
            if (fakeData == null)
            {
                throw new GDException(SsoProxyCode.InvalidIdno);
            }
            return fakeData;
        }
        else
        {
            // TODO: 正式環境（mode != dev）待實作從正式身分驗證／使用者資料庫查詢實際帳號資料並與登入 idno 綁定
            return string.Empty;
        }
    }

    private async Task RecordFailedLoginAttemptAsync(string normalizedIdno)
    {
        var failKey = GetFailedAttemptsRedisKey(normalizedIdno);
        var failedCount = await _redisDb.IncrementAsync(failKey, _failureWindow);

        if (failedCount >= _maxFailedAttempts)
        {
            var lockoutKey = GetLockoutRedisKey(normalizedIdno);
            await _redisDb.SetStringAsync(lockoutKey, DateTimeOffset.UtcNow.ToString("O"), _lockoutDuration);
            await _redisDb.RemoveAsync(failKey);
            _logger.Warn("[SSO_LOGIN_LOCKOUT_TRIGGERED] Account {Idno} locked for {LockoutMinutes} minutes after {FailedCount} failed attempts.", normalizedIdno, _lockoutDuration.TotalMinutes, failedCount);
            throw new GDException(SsoProxyCode.AccountLocked);
        }
    }

    private async Task ClearLoginFailureStateAsync(string normalizedIdno)
    {
        await _redisDb.RemoveAsync(GetFailedAttemptsRedisKey(normalizedIdno));
        await _redisDb.RemoveAsync(GetLockoutRedisKey(normalizedIdno));
    }

    private static string GetFailedAttemptsRedisKey(string normalizedIdno)
    {
        return $"{FailedAttemptsRedisKeyPrefix}{normalizedIdno.ToUpperInvariant()}";
    }

    private static string GetLockoutRedisKey(string normalizedIdno)
    {
        return $"{LockoutRedisKeyPrefix}{normalizedIdno.ToUpperInvariant()}";
    }
}
