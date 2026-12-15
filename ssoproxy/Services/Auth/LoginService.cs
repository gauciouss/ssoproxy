using System.Text.Json;
using gd.Core;
using gd.Util;
using NLog;
using ssoproxy.Core;
using ssoproxy.Models;

namespace ssoproxy.Services.Auth;

/// <summary>
/// 使用者登入服務，負責帳號驗證與雙憑證（Access Token + Refresh Token）簽發。
/// </summary>
public class LoginService : ILoginService
{
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private readonly ITokenService _tokenService;
    private readonly string _managerUsername;
    private readonly string _managerPassword;

    public LoginService(ITokenService tokenService, IConfiguration configuration)
    {
        _tokenService = tokenService;
        _managerUsername = configuration["ManagerAuth:Username"] ?? "admin";
        _managerPassword = configuration["ManagerAuth:Password"] ?? "admin123";
    }

    public async Task<LoginResult> AuthenticateAsync(string idno, string password)
    {
        var profiler = new Profiler(nameof(LoginService));
        var inputParams = new { Method = nameof(AuthenticateAsync), Idno = idno, Password = "[REDACTED]" };
        _logger.Trace(profiler.StartLog("Authenticating user. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(idno) || Util.IsEmpty(password))
            {
                throw new GDException(SsoProxyCode.MissingCredentials);
            }

            var isLegacySsoUser = string.Equals(idno, "Y789000130", StringComparison.Ordinal) &&
                                  string.Equals(password, "0000", StringComparison.Ordinal);

            var isManagerUser = string.Equals(idno, _managerUsername, StringComparison.Ordinal) &&
                                string.Equals(password, _managerPassword, StringComparison.Ordinal);

            _logger.Debug("idno: {Idno}, isLegacySsoUser: {IsLegacySsoUser}, isManagerUser: {IsManagerUser}", idno, isLegacySsoUser, isManagerUser);

            if (!isLegacySsoUser && !isManagerUser)
            {
                throw new GDException(SsoProxyCode.InvalidCredentials);
            }

            // TODO: 模擬使用者資訊，實際應從資料庫或其他來源取得
            var userJson = JsonSerializer.Serialize(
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
                }
            );

            var tokenPair = await _tokenService.IssueTokenPairAsync(idno, userJson);

            var result = new LoginResult
            {
                Success = true,
                Token = tokenPair.AccessToken,
                Idno = idno,
                ExpiresInMinutes = tokenPair.AccessExpiresInMinutes,
                RefreshToken = tokenPair.RefreshToken,
                RefreshExpiresInMinutes = tokenPair.RefreshExpiresInMinutes,
                RefreshExpiresAtUtc = tokenPair.RefreshExpiresAtUtc
            };

            _logger.Info(
                profiler.StopLog("User authenticated successfully. Input: {@Input}, Output: {@Output}"),
                inputParams,
                result);

            return result;
        }
        catch (GDException ex)
        {
            _logger.Warn(ex, profiler.StopLog("Authentication failed. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Unexpected error during authentication. Input: {@Input}"), inputParams);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }
}
