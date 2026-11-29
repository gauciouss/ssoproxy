using System.Text.Json;
using gd.Util;
using NLog;

namespace ssoproxymgr.Models;

public sealed class LoginUserSession
{
    public string Username { get; set; } = string.Empty;
    public string SsoproxyAccessToken { get; set; } = string.Empty;
    public DateTimeOffset LoginAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public static class HttpSessionExtensions
{
    public const string LoginUserSessionKey = "SSOPROXYMGR_LOGIN_USER";
    private static readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public static void SetLoginUser(this ISession session, LoginUserSession loginUser)
    {
        var profiler = new Profiler("ssoproxymgr.Models.HttpSessionExtensions.SetLoginUser");
        var safeLogUser = loginUser is null
            ? null
            : new
            {
                loginUser.Username,
                HasToken = !string.IsNullOrWhiteSpace(loginUser.SsoproxyAccessToken),
                loginUser.LoginAtUtc
            };
        _logger.Trace(profiler.StartLog("params: loginUser={@LoginUser}"), safeLogUser);

        try
        {
            ArgumentNullException.ThrowIfNull(session);
            ArgumentNullException.ThrowIfNull(loginUser);

            var json = JsonSerializer.Serialize(loginUser);
            session.SetString(LoginUserSessionKey, json);
            _logger.Info(profiler.StopLog("params: loginUser={@LoginUser}, result=SessionSaved(key={Key})"), safeLogUser, LoginUserSessionKey);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: loginUser={@LoginUser}, error={Error}"), safeLogUser, ex.Message);
            throw;
        }
    }

    public static LoginUserSession? GetLoginUser(this ISession session)
    {
        var profiler = new Profiler("ssoproxymgr.Models.HttpSessionExtensions.GetLoginUser");
        _logger.Trace(profiler.StartLog("params: sessionKey={Key}"), LoginUserSessionKey);

        try
        {
            if (session is null)
            {
                _logger.Info(profiler.StopLog("params: sessionKey={Key}, result=null"), LoginUserSessionKey);
                return null;
            }

            var json = session.GetString(LoginUserSessionKey);
            if (string.IsNullOrWhiteSpace(json))
            {
                _logger.Info(profiler.StopLog("params: sessionKey={Key}, result=null"), LoginUserSessionKey);
                return null;
            }

            var loginUser = JsonSerializer.Deserialize<LoginUserSession>(json);
            var safeResult = loginUser is null
                ? null
                : new
                {
                    loginUser.Username,
                    HasToken = !string.IsNullOrWhiteSpace(loginUser.SsoproxyAccessToken),
                    loginUser.LoginAtUtc
                };

            _logger.Info(profiler.StopLog("params: sessionKey={Key}, result={@Result}"), LoginUserSessionKey, safeResult);
            return loginUser;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: sessionKey={Key}, error={Error}"), LoginUserSessionKey, ex.Message);
            return null;
        }
    }

    public static void ClearLoginUser(this ISession session)
    {
        var profiler = new Profiler("ssoproxymgr.Models.HttpSessionExtensions.ClearLoginUser");
        _logger.Trace(profiler.StartLog("params: sessionKey={Key}"), LoginUserSessionKey);

        try
        {
            session?.Remove(LoginUserSessionKey);
            _logger.Info(profiler.StopLog("params: sessionKey={Key}, result=SessionCleared"), LoginUserSessionKey);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("params: sessionKey={Key}, error={Error}"), LoginUserSessionKey, ex.Message);
            throw;
        }
    }
}
