using System.Text.Json;
using gd.Core;
using gd.Util;
using NLog;
using ssoproxy.Core;
using ssoproxy.Models;

namespace ssoproxy.Services.Auth;

/// <summary>
/// 使用者登入服務，負責帳號驗證與 token 產生。
/// </summary>
public class LoginService : ILoginService
{
    private readonly int _tokenExpiryMinutes = 30;
    private const string DefaultJweSecret = "sso-development-jwe-secret-32-bytes";

    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private readonly ITokenService _tokenService;
    private readonly string _jweSecret;
    private readonly string _managerUsername;
    private readonly string _managerPassword;

    public LoginService(ITokenService tokenService, IConfiguration configuration)
    {
        _tokenService = tokenService;
        _jweSecret = configuration["Jwe:Secret"] ?? DefaultJweSecret;
        _tokenExpiryMinutes = configuration.GetValue<int>("Jwe:TokenExpiryMinutes", _tokenExpiryMinutes);
        _managerUsername = configuration["ManagerAuth:Username"] ?? "admin";
        _managerPassword = configuration["ManagerAuth:Password"] ?? "admin123";
    }

    public async Task<LoginResult> AuthenticateAsync(string idno, string password)
    {
        Profiler profiler = new Profiler();
        _logger.Trace(profiler.StartLog("Authenticating user. IDNO: {0}"), idno);
        if (string.IsNullOrWhiteSpace(idno) || string.IsNullOrWhiteSpace(password))
        {
            throw new GDException(SsoProxyCode.MissingCredentials);
        }

        var isLegacySsoUser = string.Equals(idno, "Y789000130", StringComparison.Ordinal) &&
                              string.Equals(password, "0000", StringComparison.Ordinal);

        var isManagerUser = string.Equals(idno, _managerUsername, StringComparison.Ordinal) &&
                            string.Equals(password, _managerPassword, StringComparison.Ordinal);

        _logger.Debug($"idno: {idno}, isLegacySsoUser: {isLegacySsoUser}, isManagerUser: {isManagerUser}");

        if (!isLegacySsoUser && !isManagerUser)
        {
            throw new GDException(SsoProxyCode.InvalidCredentials);
        }

        var token = _tokenService.GenerateJweToken(idno);
        //var userJson = JsonSerializer.Serialize(new { Username = username, Role = "Admin" });

        //TODO 模擬使用者資訊，實際應從資料庫或其他來源取得
        var userJson = JsonSerializer.Serialize(
            new[]
            {
                new {
                    ID = "Y789000130",
                    Accounts = new {
                        STK = new [] { new { acno = "7000307", bhno = "9228", name = "STK帳號" } },
                        OSB = new [] { new { acno = "20009103003", bhno = "9228", name = "OSB帳號" } }
                    }
                }
            }
        );

        await _tokenService.AddTokenAsync(token, userJson, TimeSpan.FromMinutes(_tokenExpiryMinutes));

        var result = new LoginResult
        {
            Success = true,
            Token = token,
            Idno = idno,
            ExpiresInMinutes = _tokenExpiryMinutes
        };

        _logger.Info(profiler.StopLog("User {Idno} authenticated successfully. Token: {Token}, ExpiresInMinutes: {ExpiresInMinutes}"), idno, token, _tokenExpiryMinutes);

        return result;
    }

    /*private string GenerateJweToken(string idno)
    {
        var headerJson = JsonSerializer.Serialize(new { alg = "dir", enc = "A256GCM" });
        var payloadJson = JsonSerializer.Serialize(new
        {
            sub = idno,
            iat = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            exp = DateTimeOffset.UtcNow.AddMinutes(TokenExpiryMinutes).ToUnixTimeSeconds()
        });

        var key = SHA256.HashData(Encoding.UTF8.GetBytes(_jweSecret));
        var iv = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(payloadJson);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];

        using var aes = new AesGcm(key, 16);
        aes.Encrypt(iv, plaintext, ciphertext, tag);

        var encodedHeader = Base64UrlEncode(Encoding.UTF8.GetBytes(headerJson));
        var encodedEncryptedKey = string.Empty;
        var encodedIv = Base64UrlEncode(iv);
        var encodedCiphertext = Base64UrlEncode(ciphertext);
        var encodedTag = Base64UrlEncode(tag);

        return string.Join('.', encodedHeader, encodedEncryptedKey, encodedIv, encodedCiphertext, encodedTag);
    }

    private static string Base64UrlEncode(byte[] value)
    {
        return Convert.ToBase64String(value)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }*/
}
