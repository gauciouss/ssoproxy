using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using gd.Core;
using gd.Util;
using NLog;
using ssoproxy.Core;
using ssoproxy.Models;
using ssoproxy.Repository.Redis;

namespace ssoproxy.Services.Auth;

/// <summary>
/// 負責處理 Access Token 與 Refresh Token 的簽發、驗證、原子輪換、線上索引維護、查詢與強制撤銷邏輯。
/// </summary>
public class TokenService : ITokenService
{
    /// <summary>
    /// Redis 中用於儲存有效 idno 的 key。
    /// </summary>
    public const string ActiveIdnosRedisKey = "ssoproxy:tokens:active_idnos";

    /// <summary>
    /// Redis 中 idno 所對應的 Access Token 集合 key prefix，後面會接上 idno。
    /// </summary>
    public const string IdnoTokensRedisKeyPrefix = "ssoproxy:tokens:idno:";

    /// <summary>
    /// Redis 中 Access Token 所對應的 key prefix，後面會接上 tokenId。
    /// </summary>
    public const string TokenRedisKeyPrefix = "ssoproxy:token:";

    /// <summary>
    /// Redis 中 Access Token 元數據所對應的 key prefix，後面會接上 tokenId。
    /// </summary>
    public const string TokenMetaRedisKeyPrefix = "ssoproxy:token:meta:";

    /// <summary>
    /// Redis 中有效 Refresh Token 主紀錄之 key prefix，後面會接上 refreshHash。
    /// </summary>
    public const string RefreshTokenRedisKeyPrefix = "ssoproxy:refresh:";

    /// <summary>
    /// Redis 中已消耗 Refresh Token 寬限期與重放偵測紀錄之 key prefix，後面會接上 refreshHash。
    /// </summary>
    public const string UsedRefreshRedisKeyPrefix = "ssoproxy:refresh:used:";

    /// <summary>
    /// Redis 中記錄單一 familyId 底下所有 Access tokenId 之 Set key prefix。
    /// </summary>
    public const string RefreshFamilyTokensRedisKeyPrefix = "ssoproxy:refresh:family:tokens:";

    /// <summary>
    /// Redis 中記錄單一 familyId 底下所有 refreshHash 之 Set key prefix。
    /// </summary>
    public const string RefreshFamilyRefreshesRedisKeyPrefix = "ssoproxy:refresh:family:refreshes:";

    /// <summary>
    /// Redis 中記錄指定 idno 底下所有活躍 familyId 之 Set key prefix。
    /// </summary>
    public const string RefreshIdnoFamiliesRedisKeyPrefix = "ssoproxy:refresh:idno:";

    private const int DefaultPageSize = 100;
    private const int MaxPageSize = 200;
    private const int MinimumSecretBytes = 32;
    private const int TokenIdHexLength = 64;
    private const int RefreshTokenByteLength = 32;
    private const int GraceLookupRetryCount = 3;
    private const int GraceLookupRetryDelayMs = 30;

    /// <summary>
    /// JWE HKDF Info 定值
    /// </summary>
    private const string HkdfInfoContext = "ssoproxy-jwe-a256gcm-v1";

    /// <summary>
    /// 寬限期加密快取專屬 HKDF Info 定值
    /// </summary>
    private const string GraceHkdfInfoContext = "ssoproxy-refresh-grace-v1";

    private readonly IRedisDatabase _redisDb;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Access Token 過期時間（分鐘）
    /// </summary>
    private readonly int _tokenExpiryMinutes = 30;

    /// <summary>
    /// Refresh Token 固定絕對上限（分鐘），設為 0 時停用 Refresh Token 簽發
    /// </summary>
    private readonly int _refreshTokenExpiryMinutes = 480;

    /// <summary>
    /// Refresh Token 輪換寬限期（秒）
    /// </summary>
    private readonly int _refreshGraceWindowSeconds = 10;

    private readonly byte[] _jweKey;
    private readonly byte[] _graceKey;
    private readonly string? _jweKeyId;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public TokenService(IRedisDatabase redisDb, IConfiguration configuration, TimeProvider? timeProvider = null)
    {
        _redisDb = redisDb ?? throw new ArgumentNullException(nameof(redisDb));
        ArgumentNullException.ThrowIfNull(configuration);
        _timeProvider = timeProvider ?? TimeProvider.System;

        var configuredExpiry = configuration.GetValue<int?>("Jwe:TokenExpiryMinutes")
            ?? configuration.GetValue<int?>("Jwe.TokenExpiryMinutes");
        if (configuredExpiry.HasValue && configuredExpiry.Value > 0)
        {
            _tokenExpiryMinutes = configuredExpiry.Value;
        }

        var configuredRefreshExpiry = configuration.GetValue<int?>("Jwe:RefreshTokenExpiryMinutes")
            ?? configuration.GetValue<int?>("Jwe.RefreshTokenExpiryMinutes");
        if (configuredRefreshExpiry.HasValue && configuredRefreshExpiry.Value >= 0)
        {
            _refreshTokenExpiryMinutes = configuredRefreshExpiry.Value;
        }

        var configuredGraceSeconds = configuration.GetValue<int?>("Jwe:RefreshGraceWindowSeconds")
            ?? configuration.GetValue<int?>("Jwe.RefreshGraceWindowSeconds");
        if (configuredGraceSeconds.HasValue && configuredGraceSeconds.Value >= 0)
        {
            _refreshGraceWindowSeconds = configuredGraceSeconds.Value;
        }

        var configuredSecret = configuration["Jwe:Secret"] ?? configuration["Jwe.Secret"];
        (_jweKey, _graceKey) = DeriveValidatedKeys(configuredSecret);

        var configuredKeyId = configuration["Jwe:KeyId"];
        _jweKeyId = Util.IsEmpty(configuredKeyId) ? null : configuredKeyId!.Trim();
    }

    /// <summary>
    /// 驗證 Access Token 有效性，依序檢查：JWE 解密與結構 -> exp 過期判定 -> Redis 存在性。
    /// </summary>
    public async Task<string?> ValidateTokenAsync(string? authHeader)
    {
        var profiler = new Profiler(nameof(TokenService));
        var inputParams = new { Method = nameof(ValidateTokenAsync), AuthHeader = authHeader };
        _logger.Trace(profiler.StartLog("Validating token. Input: {@Input}"), inputParams);

        if (Util.IsEmpty(authHeader))
        {
            _logger.Info(profiler.StopLog("Empty authHeader. Input: {@Input}, Output: null"), inputParams);
            return null;
        }

        var token = StripBearerPrefix(authHeader!);
        _logger.Debug("[SSO_TOKEN_VALIDATION] Extracted token: {0}", token);
        if (Util.IsEmpty(token))
        {
            _logger.Info(profiler.StopLog("Empty extracted token. Input: {@Input}, Output: null"), inputParams);
            return null;
        }

        try
        {
            // 1. 驗證 JWE 格式、AES-256-GCM 解密、kid 與 sub 合法性
            if (!TryReadTokenMetadata(token, out var idno, out _, out var expiresAtUtc) ||
                Util.IsEmpty(idno) ||
                !expiresAtUtc.HasValue)
            {
                throw new GDException(SsoProxyCode.InvalidToken);
            }

            // 2. 明確區分合法簽發但已過期之憑證（SSO-003）
            var now = _timeProvider.GetUtcNow();
            if (now > expiresAtUtc.Value)
            {
                _logger.Info(
                    "[SSO_TOKEN_EXPIRED] Access token expired. Idno={Idno}, ExpiresAtUtc={ExpiresAtUtc}, NowUtc={NowUtc}",
                    idno,
                    expiresAtUtc.Value,
                    now);
                throw new GDException(SsoProxyCode.TokenExpired);
            }

            // 3. 檢查 Redis 存在性（未過期但查無紀錄代表已登出或遭撤銷，維持 InvalidToken）
            var userInfo = await _redisDb.GetStringAsync(GetTokenRedisKey(token));
            _logger.Info("[SSO_TOKEN_VALIDATION] Token validation result: {0}", userInfo);
            if (Util.IsEmpty(userInfo))
            {
                throw new GDException(SsoProxyCode.InvalidToken);
            }

            _logger.Info(profiler.StopLog("Token validation completed successfully. Input: {@Input}, Output: {UserInfo}"), inputParams, userInfo);
            return userInfo;
        }
        catch (GDException ex)
        {
            if (string.Equals(ex.ErrorCode, SsoProxyCode.TokenExpired.Code, StringComparison.Ordinal))
            {
                _logger.Info(profiler.StopLog("[SSO_TOKEN_EXPIRED] Token expired during validation. Input: {@Input}"), inputParams);
            }
            else
            {
                _logger.Error(ex, profiler.StopLog("Token validation failed. Input: {@Input}"), inputParams);
            }

            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Redis error during token validation. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    /// <summary>
    /// 簽發 Access Token 與 Refresh Token 雙憑證，並於 Redis 建立登入鏈索引。
    /// </summary>
    public async Task<TokenPairResult> IssueTokenPairAsync(string idno, string userJson)
    {
        var profiler = new Profiler(nameof(TokenService));
        var inputParams = new { Method = nameof(IssueTokenPairAsync), Idno = idno };
        _logger.Trace(profiler.StartLog("Issuing token pair. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(idno) || userJson is null)
            {
                throw new GDException(GDExCode.InvalidInput);
            }

            var trimmedIdno = idno.Trim();
            var now = _timeProvider.GetUtcNow();

            // 緊急停用 Refresh Token（RefreshTokenExpiryMinutes == 0）時僅簽發 Access Token
            if (_refreshTokenExpiryMinutes <= 0)
            {
                var accessOnlyExpiry = TimeSpan.FromMinutes(_tokenExpiryMinutes);
                var accessOnlyToken = GenerateJweTokenInternal(trimmedIdno, accessOnlyExpiry);
                await AddTokenInternalAsync(accessOnlyToken, userJson, accessOnlyExpiry, familyId: null);

                var accessOnlyResult = new TokenPairResult
                {
                    AccessToken = accessOnlyToken,
                    AccessExpiresInMinutes = _tokenExpiryMinutes,
                    AccessExpiresAtUtc = now.Add(accessOnlyExpiry),
                    RefreshToken = string.Empty,
                    RefreshExpiresInMinutes = 0,
                    RefreshExpiresAtUtc = now,
                    FamilyId = string.Empty,
                    Idno = trimmedIdno,
                    UserJson = userJson
                };

                _logger.Info(
                    profiler.StopLog("[SSO_TOKEN_ISSUED] Issued access-only token (refresh disabled). Input: {@Input}, Output: {@Output}"),
                    inputParams,
                    accessOnlyResult);
                return accessOnlyResult;
            }

            var familyId = Guid.NewGuid().ToString("N");
            var refreshExpiry = TimeSpan.FromMinutes(_refreshTokenExpiryMinutes);
            var absoluteExpiresAtUtc = now.Add(refreshExpiry);

            var defaultAccessExpiry = TimeSpan.FromMinutes(_tokenExpiryMinutes);
            var accessExpiry = refreshExpiry < defaultAccessExpiry ? refreshExpiry : defaultAccessExpiry;
            var accessExpiresAtUtc = now.Add(accessExpiry);

            var accessToken = GenerateJweTokenInternal(trimmedIdno, accessExpiry);
            var accessTokenId = await AddTokenInternalAsync(accessToken, userJson, accessExpiry, familyId);

            var refreshToken = GenerateOpaqueRefreshToken();
            var refreshHash = ComputeTokenId(refreshToken);

            var refreshRecord = new RefreshTokenRecord
            {
                Idno = trimmedIdno,
                UserJson = userJson,
                FamilyId = familyId,
                AccessTokenId = accessTokenId,
                IssuedAtUtc = now,
                AbsoluteExpiresAtUtc = absoluteExpiresAtUtc
            };

            await _redisDb.SetStringAsync(
                GetRefreshRedisKey(refreshHash),
                JsonSerializer.Serialize(refreshRecord),
                refreshExpiry);

            await _redisDb.SetAddAsync(GetFamilyTokensKey(familyId), accessTokenId, refreshExpiry);
            await _redisDb.SetAddAsync(GetFamilyRefreshesKey(familyId), refreshHash, refreshExpiry);
            await _redisDb.SetAddAsync(GetRefreshIdnoFamiliesKey(trimmedIdno), familyId, refreshExpiry);

            var result = new TokenPairResult
            {
                AccessToken = accessToken,
                AccessExpiresInMinutes = ComputeWholeMinutes(accessExpiry),
                AccessExpiresAtUtc = accessExpiresAtUtc,
                RefreshToken = refreshToken,
                RefreshExpiresInMinutes = ComputeWholeMinutes(refreshExpiry),
                RefreshExpiresAtUtc = absoluteExpiresAtUtc,
                FamilyId = familyId,
                Idno = trimmedIdno,
                UserJson = userJson
            };

            _logger.Info(
                profiler.StopLog("[SSO_TOKEN_ISSUED] Issued token pair successfully. Input: {@Input}, Output: {@Output}"),
                inputParams,
                result);
            return result;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to issue token pair. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("[SSO_REFRESH_ERROR] Redis error while issuing token pair. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    /// <summary>
    /// 使用 Refresh Token 執行原子輪換（GETDEL），支援寬限期併發重送與逾寬限期重放攻擊偵測（Reuse Detection）。
    /// </summary>
    public async Task<TokenPairResult> RefreshTokenAsync(string refreshToken)
    {
        var profiler = new Profiler(nameof(TokenService));
        var inputParams = new { Method = nameof(RefreshTokenAsync), RefreshToken = refreshToken };
        _logger.Trace(profiler.StartLog("Refreshing token pair. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(refreshToken))
            {
                throw new GDException(SsoProxyCode.InvalidToken);
            }

            var trimmedRefreshToken = refreshToken.Trim();
            if (!IsValidOpaqueRefreshTokenFormat(trimmedRefreshToken))
            {
                _logger.Warn("[SSO_REFRESH_FAIL] Refresh token format is invalid.");
                throw new GDException(SsoProxyCode.InvalidToken);
            }

            var oldHash = ComputeTokenId(trimmedRefreshToken);
            var recordJson = await _redisDb.GetDeleteStringAsync(GetRefreshRedisKey(oldHash));

            if (!Util.IsEmpty(recordJson))
            {
                // 情境 A：成功以 GETDEL 搶得唯一輪換權
                RefreshTokenRecord? record;
                try
                {
                    record = JsonSerializer.Deserialize<RefreshTokenRecord>(recordJson!);
                }
                catch (JsonException)
                {
                    _logger.Error("[SSO_REFRESH_FAIL] Failed to deserialize RefreshTokenRecord. RefreshHash={RefreshHash}", oldHash);
                    throw new GDException(SsoProxyCode.InvalidToken);
                }

                if (record is null || Util.IsEmpty(record.Idno) || Util.IsEmpty(record.FamilyId))
                {
                    throw new GDException(SsoProxyCode.InvalidToken);
                }

                var now = _timeProvider.GetUtcNow();
                if (now >= record.AbsoluteExpiresAtUtc)
                {
                    await RevokeFamilyInternalAsync(record.FamilyId, record.Idno);
                    _logger.Info(
                        "[SSO_TOKEN_EXPIRED] Refresh token reached absolute expiry. Idno={Idno}, FamilyId={FamilyId}, AbsoluteExpiresAtUtc={AbsoluteExpiresAtUtc}",
                        record.Idno,
                        record.FamilyId,
                        record.AbsoluteExpiresAtUtc);
                    throw new GDException(SsoProxyCode.TokenExpired);
                }

                var remaining = record.AbsoluteExpiresAtUtc - now;
                var defaultAccessExpiry = TimeSpan.FromMinutes(_tokenExpiryMinutes);
                var accessExpiry = remaining < defaultAccessExpiry ? remaining : defaultAccessExpiry;
                var accessExpiresAtUtc = now.Add(accessExpiry);

                var newAccessToken = GenerateJweTokenInternal(record.Idno, accessExpiry);
                var newAccessTokenId = await AddTokenInternalAsync(newAccessToken, record.UserJson, accessExpiry, record.FamilyId);

                var newRefreshToken = GenerateOpaqueRefreshToken();
                var newRefreshHash = ComputeTokenId(newRefreshToken);

                var nextRecord = new RefreshTokenRecord
                {
                    Idno = record.Idno,
                    UserJson = record.UserJson,
                    FamilyId = record.FamilyId,
                    AccessTokenId = newAccessTokenId,
                    IssuedAtUtc = now,
                    AbsoluteExpiresAtUtc = record.AbsoluteExpiresAtUtc
                };

                await _redisDb.SetStringAsync(
                    GetRefreshRedisKey(newRefreshHash),
                    JsonSerializer.Serialize(nextRecord),
                    remaining);

                await _redisDb.SetAddAsync(GetFamilyTokensKey(record.FamilyId), newAccessTokenId, remaining);
                await _redisDb.SetAddAsync(GetFamilyRefreshesKey(record.FamilyId), newRefreshHash, remaining);
                await _redisDb.SetAddAsync(GetRefreshIdnoFamiliesKey(record.Idno), record.FamilyId, remaining);

                var result = new TokenPairResult
                {
                    AccessToken = newAccessToken,
                    AccessExpiresInMinutes = ComputeWholeMinutes(accessExpiry),
                    AccessExpiresAtUtc = accessExpiresAtUtc,
                    RefreshToken = newRefreshToken,
                    RefreshExpiresInMinutes = ComputeWholeMinutes(remaining),
                    RefreshExpiresAtUtc = record.AbsoluteExpiresAtUtc,
                    FamilyId = record.FamilyId,
                    Idno = record.Idno,
                    UserJson = record.UserJson
                };

                var encryptedGraceResult = EncryptGraceResult(result, oldHash);
                var usedRecord = new UsedRefreshRecord
                {
                    Idno = record.Idno,
                    FamilyId = record.FamilyId,
                    RotatedAtUtc = now,
                    GraceUntilUtc = now.AddSeconds(_refreshGraceWindowSeconds),
                    EncryptedGraceResult = encryptedGraceResult
                };

                await _redisDb.SetStringAsync(
                    GetUsedRefreshRedisKey(oldHash),
                    JsonSerializer.Serialize(usedRecord),
                    remaining);

                // BR-08：若舊 Access Token 尚未過期，將其 TTL 縮短至寬限期（縮短失敗不應掩蓋已完成的輪換）
                await TryShortenOldAccessTokenTtlAsync(record.AccessTokenId);

                _logger.Info(
                    profiler.StopLog("[SSO_REFRESH_SUCCESS] Rotated refresh token successfully. Input: {@Input}, Output: {@Output}"),
                    inputParams,
                    result);
                return result;
            }

            // 情境 B：GETDEL 回傳 null，查詢已消耗紀錄並處理跨節點寫入時間差（最多重試 3 次 × 30ms）
            var usedKey = GetUsedRefreshRedisKey(oldHash);
            var usedJson = await _redisDb.GetStringAsync(usedKey);
            for (var attempt = 0; attempt < GraceLookupRetryCount && Util.IsEmpty(usedJson); attempt++)
            {
                await Task.Delay(GraceLookupRetryDelayMs);
                usedJson = await _redisDb.GetStringAsync(usedKey);
            }

            if (Util.IsEmpty(usedJson))
            {
                _logger.Info(
                    "[SSO_TOKEN_EXPIRED] Refresh token not found in active or used store. RefreshHash={RefreshHash}",
                    oldHash);
                throw new GDException(SsoProxyCode.TokenExpired);
            }

            UsedRefreshRecord? used;
            try
            {
                used = JsonSerializer.Deserialize<UsedRefreshRecord>(usedJson!);
            }
            catch (JsonException)
            {
                _logger.Error("[SSO_REFRESH_FAIL] Failed to deserialize UsedRefreshRecord. RefreshHash={RefreshHash}", oldHash);
                throw new GDException(SsoProxyCode.InvalidToken);
            }

            if (used is null || Util.IsEmpty(used.FamilyId) || Util.IsEmpty(used.Idno))
            {
                throw new GDException(SsoProxyCode.InvalidToken);
            }

            var currentUtc = _timeProvider.GetUtcNow();
            if (currentUtc <= used.GraceUntilUtc)
            {
                var cachedPair = TryDecryptGraceResult(used.EncryptedGraceResult, oldHash);
                if (cachedPair is null)
                {
                    _logger.Error(
                        "[SSO_REFRESH_FAIL] Failed to decrypt grace result. Idno={Idno}, FamilyId={FamilyId}, RefreshHash={RefreshHash}",
                        used.Idno,
                        used.FamilyId,
                        oldHash);
                    throw new GDException(SsoProxyCode.InvalidToken);
                }

                _logger.Info(
                    profiler.StopLog("[SSO_REFRESH_GRACE_HIT] Returned cached token pair within grace window. Input: {@Input}, Output: {@Output}"),
                    inputParams,
                    cachedPair);
                return cachedPair;
            }

            // 逾寬限期重送舊 Refresh Token：觸發 Reuse Detection，僅吊銷該 familyId
            await RevokeFamilyInternalAsync(used.FamilyId, used.Idno);
            _logger.Warn(
                "[SSO_REFRESH_REUSE_DETECTED] Replayed consumed refresh token beyond grace window; revoked family. Idno={Idno}, FamilyId={FamilyId}, RefreshHash={RefreshHash}",
                used.Idno,
                used.FamilyId,
                oldHash);
            throw new GDException(SsoProxyCode.InvalidToken);
        }
        catch (GDException ex)
        {
            _logger.Warn(ex, profiler.StopLog("[SSO_REFRESH_FAIL] Refresh token rejected. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("[SSO_REFRESH_ERROR] Redis error during refresh token rotation. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    /// <summary>
    /// 依 Access Token 反查所屬登入鏈並立即撤銷整條 familyId（含所有關聯 Access 與 Refresh Token）。
    /// </summary>
    public async Task<bool> RevokeSessionByAccessTokenAsync(string accessToken)
    {
        var profiler = new Profiler(nameof(TokenService));
        var inputParams = new { Method = nameof(RevokeSessionByAccessTokenAsync), AccessToken = accessToken };
        _logger.Trace(profiler.StartLog("Revoking session by access token. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(accessToken))
            {
                _logger.Info(profiler.StopLog("Empty access token ignored. Input: {@Input}, Output: false"), inputParams);
                return false;
            }

            var cleaned = StripBearerPrefix(accessToken);
            if (Util.IsEmpty(cleaned))
            {
                _logger.Info(profiler.StopLog("Empty cleaned access token ignored. Input: {@Input}, Output: false"), inputParams);
                return false;
            }

            var tokenId = IsTokenIdHex(cleaned) ? cleaned.ToLowerInvariant() : ComputeTokenId(cleaned);
            var (idno, familyId) = await ReadTokenIndexMetadataAsync(tokenId);

            if (Util.IsEmpty(idno) && !IsTokenIdHex(cleaned) &&
                TryReadTokenMetadata(cleaned, out var parsedIdno, out _, out _))
            {
                idno = parsedIdno;
            }

            var removedAccess = await _redisDb.RemoveAsync(GetTokenRedisKeyById(tokenId));
            await _redisDb.RemoveAsync(GetTokenMetaRedisKey(tokenId));

            var revokedFamily = false;
            if (!Util.IsEmpty(familyId))
            {
                revokedFamily = await RevokeFamilyInternalAsync(familyId!, idno);
            }
            else if (!Util.IsEmpty(idno))
            {
                await CleanupIdnoIndexAfterTokenRemovalAsync(idno!, tokenId);
            }

            var result = removedAccess || revokedFamily;
            _logger.Info(
                profiler.StopLog("Revoked session by access token. Input: {@Input}, Output: {Result}"),
                inputParams,
                result);
            return result;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to revoke session by access token. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Redis error while revoking session by access token. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    /// <summary>
    /// 依 Refresh Token 反查所屬登入鏈並立即撤銷整條 familyId（含所有關聯 Access 與 Refresh Token）。
    /// </summary>
    public async Task<bool> RevokeSessionByRefreshTokenAsync(string refreshToken)
    {
        var profiler = new Profiler(nameof(TokenService));
        var inputParams = new { Method = nameof(RevokeSessionByRefreshTokenAsync), RefreshToken = refreshToken };
        _logger.Trace(profiler.StartLog("Revoking session by refresh token. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(refreshToken))
            {
                _logger.Info(profiler.StopLog("Empty refresh token ignored. Input: {@Input}, Output: false"), inputParams);
                return false;
            }

            var refreshHash = ComputeTokenId(refreshToken.Trim());
            string? familyId = null;
            string? idno = null;

            var activeKey = GetRefreshRedisKey(refreshHash);
            var activeJson = await _redisDb.GetStringAsync(activeKey);
            if (!Util.IsEmpty(activeJson))
            {
                try
                {
                    var activeRecord = JsonSerializer.Deserialize<RefreshTokenRecord>(activeJson!);
                    familyId = activeRecord?.FamilyId;
                    idno = activeRecord?.Idno;
                }
                catch (JsonException)
                {
                    // 忽略損壞資料，仍強制刪除該 key
                }
            }

            var usedKey = GetUsedRefreshRedisKey(refreshHash);
            if (Util.IsEmpty(familyId))
            {
                var usedJson = await _redisDb.GetStringAsync(usedKey);
                if (!Util.IsEmpty(usedJson))
                {
                    try
                    {
                        var usedRecord = JsonSerializer.Deserialize<UsedRefreshRecord>(usedJson!);
                        familyId = usedRecord?.FamilyId;
                        idno = usedRecord?.Idno;
                    }
                    catch (JsonException)
                    {
                        // 忽略損壞資料，仍強制刪除該 key
                    }
                }
            }

            var removedActive = await _redisDb.RemoveAsync(activeKey);
            var removedUsed = await _redisDb.RemoveAsync(usedKey);

            var revokedFamily = false;
            if (!Util.IsEmpty(familyId))
            {
                revokedFamily = await RevokeFamilyInternalAsync(familyId!, idno);
            }

            var result = removedActive || removedUsed || revokedFamily;
            _logger.Info(
                profiler.StopLog("Revoked session by refresh token. Input: {@Input}, Output: {Result}"),
                inputParams,
                result);
            return result;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to revoke session by refresh token. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Redis error while revoking session by refresh token. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    /// <summary>
    /// 新增 Access Token 到 Redis，並同步更新線上 idno 索引。
    /// </summary>
    public async Task AddTokenAsync(string token, string userJson, TimeSpan? expiry = null)
    {
        var profiler = new Profiler(nameof(TokenService));
        var inputParams = new { Method = nameof(AddTokenAsync), Token = token, Expiry = expiry };
        _logger.Trace(profiler.StartLog("Adding token to Redis. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(token) || userJson is null)
            {
                throw new GDException(GDExCode.InvalidInput);
            }

            await AddTokenInternalAsync(token, userJson, expiry, familyId: null);
            _logger.Info(profiler.StopLog("Added token and updated index. Input: {@Input}, Output: void"), inputParams);
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to add token. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Redis error while adding token. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    public async Task<bool> RemoveTokenAsync(string token)
    {
        var profiler = new Profiler(nameof(TokenService));
        var inputParams = new { Method = nameof(RemoveTokenAsync), Token = token };
        _logger.Trace(profiler.StartLog("Removing token from Redis. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(token))
            {
                _logger.Info(profiler.StopLog("Empty token ignored. Input: {@Input}, Output: false"), inputParams);
                return false;
            }

            var tokenId = ComputeTokenId(token);
            var (metaIdno, familyId) = await ReadTokenIndexMetadataAsync(tokenId);
            var removed = await _redisDb.RemoveAsync(GetTokenRedisKeyById(tokenId));
            await _redisDb.RemoveAsync(GetTokenMetaRedisKey(tokenId));

            var idno = metaIdno;
            if (Util.IsEmpty(idno) && TryReadTokenMetadata(token, out var parsedIdno, out _, out _))
            {
                idno = parsedIdno;
            }

            if (!Util.IsEmpty(familyId))
            {
                await RevokeFamilyInternalAsync(familyId!, idno);
            }
            else if (!Util.IsEmpty(idno))
            {
                await CleanupIdnoIndexAfterTokenRemovalAsync(idno!, tokenId);
            }

            _logger.Info(profiler.StopLog("Removed token from Redis. Input: {@Input}, Output: {Removed}"), inputParams, removed);
            return removed;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to remove token. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Redis error while removing token. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    public async Task<OnlineTokenPageResult> GetOnlineIdnosAsync(string? idnoKeyword = null, int page = 1, int pageSize = DefaultPageSize)
    {
        var profiler = new Profiler(nameof(TokenService));
        var normalizedPage = page < 1 ? 1 : page;
        var normalizedPageSize = pageSize < 1 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);
        var normalizedKeyword = Util.IsEmpty(idnoKeyword) ? null : idnoKeyword!.Trim();
        var inputParams = new
        {
            Method = nameof(GetOnlineIdnosAsync),
            IdnoKeyword = normalizedKeyword,
            Page = normalizedPage,
            PageSize = normalizedPageSize
        };
        _logger.Trace(profiler.StartLog("Querying online idnos. Input: {@Input}"), inputParams);

        try
        {
            var now = _timeProvider.GetUtcNow();
            var nowUnix = now.ToUnixTimeSeconds();
            await _redisDb.SortedSetRemoveRangeByScoreAsync(ActiveIdnosRedisKey, double.NegativeInfinity, nowUnix);

            var activeIdnos = await _redisDb.SortedSetRangeByScoreDescendingAsync(ActiveIdnosRedisKey);
            IEnumerable<string> filteredIdnos = activeIdnos;
            if (!Util.IsEmpty(normalizedKeyword))
            {
                filteredIdnos = activeIdnos.Where(id => id.Contains(normalizedKeyword!, StringComparison.OrdinalIgnoreCase));
            }

            var liveSummaries = new List<OnlineIdnoSummary>();
            foreach (var idno in filteredIdnos)
            {
                var summary = await BuildLiveIdnoSummaryAsync(idno, now);
                if (summary is not null)
                {
                    liveSummaries.Add(summary);
                }
            }

            var totalCount = liveSummaries.Count;
            var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling((double)totalCount / normalizedPageSize);
            var pagedItems = liveSummaries
                .Skip((normalizedPage - 1) * normalizedPageSize)
                .Take(normalizedPageSize)
                .ToList();

            var result = new OnlineTokenPageResult
            {
                Page = normalizedPage,
                PageSize = normalizedPageSize,
                TotalCount = totalCount,
                TotalPages = totalPages,
                Items = pagedItems
            };

            _logger.Info(
                profiler.StopLog("Queried online idnos. Input: {@Input}, OutputCount: {Count}, TotalCount: {TotalCount}"),
                inputParams,
                pagedItems.Count,
                totalCount);
            return result;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to query online idnos. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Redis error while querying online idnos. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    public async Task<RevokeIdnoTokensResult> RevokeTokensByIdnoAsync(string idno)
    {
        var profiler = new Profiler(nameof(TokenService));
        var inputParams = new { Method = nameof(RevokeTokensByIdnoAsync), Idno = idno };
        _logger.Trace(profiler.StartLog("Revoking all tokens for idno. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(idno))
            {
                throw new GDException(GDExCode.InvalidInput);
            }

            var trimmedIdno = idno.Trim();
            var idnoKey = GetIdnoTokensKey(trimmedIdno);
            var tokenIds = await _redisDb.SetMembersAsync(idnoKey);

            var revokedCount = 0;
            foreach (var tokenId in tokenIds)
            {
                if (await _redisDb.RemoveAsync(GetTokenRedisKeyById(tokenId)))
                {
                    revokedCount++;
                }

                await _redisDb.RemoveAsync(GetTokenMetaRedisKey(tokenId));
            }

            await _redisDb.RemoveAsync(idnoKey);
            await _redisDb.SortedSetRemoveAsync(ActiveIdnosRedisKey, trimmedIdno);

            // BR-11：同步吊銷該帳號底下所有 Refresh Token 登入鏈
            var idnoFamiliesKey = GetRefreshIdnoFamiliesKey(trimmedIdno);
            var familyIds = await _redisDb.SetMembersAsync(idnoFamiliesKey);
            foreach (var familyId in familyIds)
            {
                await RevokeFamilyInternalAsync(familyId, trimmedIdno);
            }

            await _redisDb.RemoveAsync(idnoFamiliesKey);

            var result = new RevokeIdnoTokensResult
            {
                Idno = trimmedIdno,
                RevokedCount = revokedCount,
                RevokedAtUtc = _timeProvider.GetUtcNow()
            };

            _logger.Info(profiler.StopLog("Revoked all tokens for idno. Input: {@Input}, Output: {@Output}"), inputParams, result);
            return result;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to revoke tokens for idno. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Redis error while revoking tokens for idno. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    public async Task<RevokeSingleTokenResult> RevokeSingleTokenAsync(string token)
    {
        var profiler = new Profiler(nameof(TokenService));
        var trimmedInput = token?.Trim() ?? string.Empty;
        var tokenId = IsTokenIdHex(trimmedInput)
            ? trimmedInput.ToLowerInvariant()
            : (Util.IsEmpty(trimmedInput) ? string.Empty : ComputeTokenId(trimmedInput));
        var inputParams = new { Method = nameof(RevokeSingleTokenAsync), TokenId = tokenId };
        _logger.Trace(profiler.StartLog("Revoking single token. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(trimmedInput))
            {
                throw new GDException(GDExCode.InvalidInput);
            }

            var (idno, familyId) = await ReadTokenIndexMetadataAsync(tokenId);

            if (Util.IsEmpty(idno) && !IsTokenIdHex(trimmedInput) &&
                TryReadTokenMetadata(trimmedInput, out var parsedIdno, out _, out _))
            {
                idno = parsedIdno;
            }

            var removed = await _redisDb.RemoveAsync(GetTokenRedisKeyById(tokenId));
            await _redisDb.RemoveAsync(GetTokenMetaRedisKey(tokenId));

            // BR-11：單筆撤銷連動吊銷同 familyId 登入鏈之所有 Refresh Token，不影響其他裝置
            if (!Util.IsEmpty(familyId))
            {
                await RevokeFamilyInternalAsync(familyId!, idno);
            }
            else if (!Util.IsEmpty(idno))
            {
                await CleanupIdnoIndexAfterTokenRemovalAsync(idno!, tokenId);
            }

            var result = new RevokeSingleTokenResult
            {
                Revoked = removed,
                RevokedAtUtc = _timeProvider.GetUtcNow()
            };

            _logger.Info(profiler.StopLog("Revoked single token. Input: {@Input}, Output: {@Output}"), inputParams, result);
            return result;
        }
        catch (GDException ex)
        {
            _logger.Error(ex, profiler.StopLog("Failed to revoke single token. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Redis error while revoking single token. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }

    public string GenerateJweToken(params string[] idno)
    {
        return GenerateJweTokenInternal(idno[0], TimeSpan.FromMinutes(_tokenExpiryMinutes));
    }

    public bool CheckJWEToken(string token)
    {
        if (!TryReadTokenMetadata(token, out var idno, out _, out var expiresAtUtc))
        {
            return false;
        }

        if (Util.IsEmpty(idno) || !expiresAtUtc.HasValue)
        {
            return false;
        }

        return _timeProvider.GetUtcNow() <= expiresAtUtc.Value;
    }

    /// <summary>
    /// 嘗試由 JWE Access Token 解析其絕對過期時間（UTC），供 Header-to-Cookie 橋接對齊 Cookie 過期時間。
    /// </summary>
    public bool TryGetTokenExpiryUtc(string token, out DateTimeOffset expiresAtUtc)
    {
        expiresAtUtc = default;
        if (Util.IsEmpty(token))
        {
            return false;
        }

        var rawToken = StripBearerPrefix(token);
        if (Util.IsEmpty(rawToken))
        {
            return false;
        }

        if (TryReadTokenMetadata(rawToken, out _, out _, out var parsedExpiry) && parsedExpiry.HasValue)
        {
            expiresAtUtc = parsedExpiry.Value;
            return true;
        }

        return false;
    }

    private string GenerateJweTokenInternal(string idno, TimeSpan expiry)
    {
        var now = _timeProvider.GetUtcNow();
        var headerJson = Util.IsEmpty(_jweKeyId)
            ? JsonSerializer.Serialize(new { alg = "dir", enc = "A256GCM" })
            : JsonSerializer.Serialize(new { alg = "dir", enc = "A256GCM", kid = _jweKeyId });

        var payloadJson = JsonSerializer.Serialize(new
        {
            jti = Guid.NewGuid().ToString("N"),
            sub = idno,
            iat = now.ToUnixTimeSeconds(),
            exp = now.Add(expiry).ToUnixTimeSeconds()
        });

        var encodedHeader = Base64UrlEncode(Encoding.UTF8.GetBytes(headerJson));
        var aad = Encoding.ASCII.GetBytes(encodedHeader);
        var iv = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(payloadJson);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];

        try
        {
            using var aes = new AesGcm(_jweKey, 16);
            aes.Encrypt(iv, plaintext, ciphertext, tag, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }

        var encodedEncryptedKey = string.Empty;
        var encodedIv = Base64UrlEncode(iv);
        var encodedCiphertext = Base64UrlEncode(ciphertext);
        var encodedTag = Base64UrlEncode(tag);

        return string.Join('.', encodedHeader, encodedEncryptedKey, encodedIv, encodedCiphertext, encodedTag);
    }

    private async Task<string> AddTokenInternalAsync(string token, string userJson, TimeSpan? expiry, string? familyId)
    {
        var effectiveExpiry = expiry ?? TimeSpan.FromMinutes(_tokenExpiryMinutes);
        var tokenId = ComputeTokenId(token);
        var tokenKey = GetTokenRedisKeyById(tokenId);
        await _redisDb.SetStringAsync(tokenKey, userJson, effectiveExpiry);

        if (TryReadTokenMetadata(token, out var idno, out var issuedAtUtc, out var expiresAtUtc) && !Util.IsEmpty(idno))
        {
            var metaJson = JsonSerializer.Serialize(new TokenIndexMetadata
            {
                Idno = idno,
                MaskedToken = MaskTokenPreview(token),
                IssuedAtUtc = issuedAtUtc,
                ExpiresAtUtc = expiresAtUtc,
                FamilyId = familyId
            });
            await _redisDb.SetStringAsync(GetTokenMetaRedisKey(tokenId), metaJson, effectiveExpiry);

            var idnoKey = GetIdnoTokensKey(idno);
            await _redisDb.SetAddAsync(idnoKey, tokenId, effectiveExpiry);

            var expiryUnix = (expiresAtUtc ?? _timeProvider.GetUtcNow().Add(effectiveExpiry)).ToUnixTimeSeconds();
            var existingScore = await _redisDb.SortedSetScoreAsync(ActiveIdnosRedisKey, idno);
            if (!existingScore.HasValue || expiryUnix > existingScore.Value)
            {
                await _redisDb.SortedSetAddAsync(ActiveIdnosRedisKey, idno, expiryUnix);
            }
        }

        return tokenId;
    }

    private async Task<bool> RevokeFamilyInternalAsync(string familyId, string? knownIdno = null)
    {
        if (Util.IsEmpty(familyId))
        {
            return false;
        }

        var familyTokensKey = GetFamilyTokensKey(familyId);
        var familyRefreshesKey = GetFamilyRefreshesKey(familyId);

        var tokenIds = await _redisDb.SetMembersAsync(familyTokensKey);
        var refreshHashes = await _redisDb.SetMembersAsync(familyRefreshesKey);

        var idno = knownIdno;
        var anyRemoved = false;

        foreach (var tokenId in tokenIds)
        {
            if (Util.IsEmpty(idno))
            {
                var (metaIdno, _) = await ReadTokenIndexMetadataAsync(tokenId);
                if (!Util.IsEmpty(metaIdno))
                {
                    idno = metaIdno;
                }
            }

            if (await _redisDb.RemoveAsync(GetTokenRedisKeyById(tokenId)))
            {
                anyRemoved = true;
            }

            await _redisDb.RemoveAsync(GetTokenMetaRedisKey(tokenId));
            if (!Util.IsEmpty(idno))
            {
                await _redisDb.SetRemoveAsync(GetIdnoTokensKey(idno!), tokenId);
            }
        }

        foreach (var refreshHash in refreshHashes)
        {
            if (await _redisDb.RemoveAsync(GetRefreshRedisKey(refreshHash)))
            {
                anyRemoved = true;
            }

            if (await _redisDb.RemoveAsync(GetUsedRefreshRedisKey(refreshHash)))
            {
                anyRemoved = true;
            }
        }

        if (await _redisDb.RemoveAsync(familyTokensKey))
        {
            anyRemoved = true;
        }

        if (await _redisDb.RemoveAsync(familyRefreshesKey))
        {
            anyRemoved = true;
        }

        if (!Util.IsEmpty(idno))
        {
            var idnoFamiliesKey = GetRefreshIdnoFamiliesKey(idno!);
            await _redisDb.SetRemoveAsync(idnoFamiliesKey, familyId);
            var remainingFamilies = await _redisDb.SetMembersAsync(idnoFamiliesKey);
            if (remainingFamilies.Length == 0)
            {
                await _redisDb.RemoveAsync(idnoFamiliesKey);
            }

            await RecalculateIdnoOnlineIndexAsync(idno!);
        }

        return anyRemoved;
    }

    private async Task TryShortenOldAccessTokenTtlAsync(string? oldAccessTokenId)
    {
        if (Util.IsEmpty(oldAccessTokenId))
        {
            return;
        }

        try
        {
            var oldAccessKey = GetTokenRedisKeyById(oldAccessTokenId!);
            var oldMetaKey = GetTokenMetaRedisKey(oldAccessTokenId!);
            var graceWindow = TimeSpan.FromSeconds(Math.Max(1, _refreshGraceWindowSeconds));

            var currentTtl = await _redisDb.GetTimeToLiveAsync(oldAccessKey);
            if (currentTtl.HasValue)
            {
                if (currentTtl.Value > graceWindow)
                {
                    await _redisDb.KeyExpireAsync(oldAccessKey, graceWindow);
                    await _redisDb.KeyExpireAsync(oldMetaKey, graceWindow);
                }
            }
            else if (await _redisDb.KeyExistsAsync(oldAccessKey))
            {
                await _redisDb.KeyExpireAsync(oldAccessKey, graceWindow);
                await _redisDb.KeyExpireAsync(oldMetaKey, graceWindow);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "[SSO_REFRESH_SHORTEN_TTL_FAIL] Failed to shorten previous access token TTL. TokenId={TokenId}", oldAccessTokenId);
        }
    }

    private async Task<(string? Idno, string? FamilyId)> ReadTokenIndexMetadataAsync(string tokenId)
    {
        var metaJson = await _redisDb.GetStringAsync(GetTokenMetaRedisKey(tokenId));
        if (Util.IsEmpty(metaJson))
        {
            return (null, null);
        }

        try
        {
            var meta = JsonSerializer.Deserialize<TokenIndexMetadata>(metaJson!);
            return (meta?.Idno, meta?.FamilyId);
        }
        catch (JsonException)
        {
            // 忽略損壞的中繼資料，繼續執行撤銷
            return (null, null);
        }
    }

    private string EncryptGraceResult(TokenPairResult pair, string oldRefreshHash)
    {
        var payloadJson = JsonSerializer.Serialize(pair);
        var plaintext = Encoding.UTF8.GetBytes(payloadJson);
        var iv = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        var aad = Encoding.ASCII.GetBytes(oldRefreshHash);

        try
        {
            using var aes = new AesGcm(_graceKey, 16);
            aes.Encrypt(iv, plaintext, ciphertext, tag, aad);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }

        return string.Join('.', Base64UrlEncode(iv), Base64UrlEncode(ciphertext), Base64UrlEncode(tag));
    }

    private TokenPairResult? TryDecryptGraceResult(string encryptedGraceResult, string oldRefreshHash)
    {
        if (Util.IsEmpty(encryptedGraceResult))
        {
            return null;
        }

        var parts = encryptedGraceResult.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }

        try
        {
            var iv = Base64UrlDecodeBytes(parts[0]);
            var ciphertext = Base64UrlDecodeBytes(parts[1]);
            var tag = Base64UrlDecodeBytes(parts[2]);
            var aad = Encoding.ASCII.GetBytes(oldRefreshHash);
            var plaintext = new byte[ciphertext.Length];

            string payloadJson;
            try
            {
                using var aes = new AesGcm(_graceKey, 16);
                aes.Decrypt(iv, ciphertext, tag, plaintext, aad);
                payloadJson = Encoding.UTF8.GetString(plaintext);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }

            return JsonSerializer.Deserialize<TokenPairResult>(payloadJson);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task<OnlineIdnoSummary?> BuildLiveIdnoSummaryAsync(string idno, DateTimeOffset now)
    {
        var idnoKey = GetIdnoTokensKey(idno);
        var tokenIds = await _redisDb.SetMembersAsync(idnoKey);
        if (tokenIds.Length == 0)
        {
            await _redisDb.SortedSetRemoveAsync(ActiveIdnosRedisKey, idno);
            return null;
        }

        var activeDetails = new List<ActiveTokenDetail>();
        foreach (var tokenId in tokenIds)
        {
            var tokenKey = GetTokenRedisKeyById(tokenId);
            var ttl = await _redisDb.GetTimeToLiveAsync(tokenKey);
            var exists = ttl.HasValue || await _redisDb.KeyExistsAsync(tokenKey);
            if (!exists)
            {
                await _redisDb.SetRemoveAsync(idnoKey, tokenId);
                await _redisDb.RemoveAsync(GetTokenMetaRedisKey(tokenId));
                continue;
            }

            string maskedToken = MaskTokenIdPreview(tokenId);
            DateTimeOffset? issuedAtUtc = null;
            DateTimeOffset? tokenExpiresAtUtc = null;

            var metaJson = await _redisDb.GetStringAsync(GetTokenMetaRedisKey(tokenId));
            if (!Util.IsEmpty(metaJson))
            {
                try
                {
                    var meta = JsonSerializer.Deserialize<TokenIndexMetadata>(metaJson!);
                    if (meta is not null)
                    {
                        if (!Util.IsEmpty(meta.MaskedToken))
                        {
                            maskedToken = meta.MaskedToken;
                        }

                        issuedAtUtc = meta.IssuedAtUtc;
                        tokenExpiresAtUtc = meta.ExpiresAtUtc;
                    }
                }
                catch (JsonException)
                {
                    // 忽略異常的中繼資料，改用遮罩後的 TokenId 顯示
                }
            }

            var effectiveExpiresAtUtc = ttl.HasValue
                ? now.Add(ttl.Value)
                : tokenExpiresAtUtc;

            var remainingSeconds = ttl.HasValue
                ? Math.Max(0L, (long)Math.Ceiling(ttl.Value.TotalSeconds))
                : effectiveExpiresAtUtc.HasValue
                    ? Math.Max(0L, (long)Math.Ceiling((effectiveExpiresAtUtc.Value - now).TotalSeconds))
                    : 0L;

            if (effectiveExpiresAtUtc.HasValue && remainingSeconds <= 0)
            {
                await _redisDb.RemoveAsync(tokenKey);
                await _redisDb.RemoveAsync(GetTokenMetaRedisKey(tokenId));
                await _redisDb.SetRemoveAsync(idnoKey, tokenId);
                continue;
            }

            activeDetails.Add(new ActiveTokenDetail
            {
                TokenId = tokenId,
                MaskedToken = maskedToken,
                IssuedAtUtc = issuedAtUtc,
                ExpiresAtUtc = effectiveExpiresAtUtc,
                RemainingSeconds = remainingSeconds
            });
        }

        if (Util.IsEmpty(activeDetails))
        {
            await _redisDb.RemoveAsync(idnoKey);
            await _redisDb.SortedSetRemoveAsync(ActiveIdnosRedisKey, idno);
            return null;
        }

        var orderedDetails = activeDetails
            .OrderByDescending(x => x.RemainingSeconds)
            .ToList();

        return new OnlineIdnoSummary
        {
            Idno = idno,
            ActiveTokenCount = orderedDetails.Count,
            LatestIssuedAtUtc = orderedDetails.Max(x => x.IssuedAtUtc),
            LatestExpiresAtUtc = orderedDetails.Max(x => x.ExpiresAtUtc),
            MaxRemainingSeconds = orderedDetails.Max(x => x.RemainingSeconds),
            Tokens = orderedDetails
        };
    }

    private async Task CleanupIdnoIndexAfterTokenRemovalAsync(string idno, string removedTokenId)
    {
        var idnoKey = GetIdnoTokensKey(idno);
        await _redisDb.SetRemoveAsync(idnoKey, removedTokenId);
        await RecalculateIdnoOnlineIndexAsync(idno);
    }

    private async Task RecalculateIdnoOnlineIndexAsync(string idno)
    {
        var idnoKey = GetIdnoTokensKey(idno);
        var remainingTokenIds = await _redisDb.SetMembersAsync(idnoKey);
        var hasLiveToken = false;
        long maxExpiryUnix = 0;
        var now = _timeProvider.GetUtcNow();

        foreach (var candidateId in remainingTokenIds)
        {
            var tokenKey = GetTokenRedisKeyById(candidateId);
            var ttl = await _redisDb.GetTimeToLiveAsync(tokenKey);
            var exists = ttl.HasValue || await _redisDb.KeyExistsAsync(tokenKey);
            if (!exists)
            {
                await _redisDb.SetRemoveAsync(idnoKey, candidateId);
                await _redisDb.RemoveAsync(GetTokenMetaRedisKey(candidateId));
                continue;
            }

            hasLiveToken = true;
            var expiryUnix = ttl.HasValue
                ? now.Add(ttl.Value).ToUnixTimeSeconds()
                : now.AddMinutes(_tokenExpiryMinutes).ToUnixTimeSeconds();
            if (expiryUnix > maxExpiryUnix)
            {
                maxExpiryUnix = expiryUnix;
            }
        }

        if (!hasLiveToken)
        {
            await _redisDb.RemoveAsync(idnoKey);
            await _redisDb.SortedSetRemoveAsync(ActiveIdnosRedisKey, idno);
        }
        else if (maxExpiryUnix > 0)
        {
            await _redisDb.SortedSetAddAsync(ActiveIdnosRedisKey, idno, maxExpiryUnix);
        }
    }

    private bool TryReadTokenMetadata(
        string token,
        out string idno,
        out DateTimeOffset? issuedAtUtc,
        out DateTimeOffset? expiresAtUtc)
    {
        idno = string.Empty;
        issuedAtUtc = null;
        expiresAtUtc = null;

        if (Util.IsEmpty(token))
        {
            return false;
        }

        var parts = token.Split('.');
        if (parts.Length != 5)
        {
            return false;
        }

        try
        {
            var headerJson = Base64UrlDecode(parts[0]);
            using var headerDoc = JsonDocument.Parse(headerJson);
            if (!headerDoc.RootElement.TryGetProperty("alg", out var algProperty) ||
                !headerDoc.RootElement.TryGetProperty("enc", out var encProperty))
            {
                return false;
            }

            var alg = algProperty.GetString();
            var enc = encProperty.GetString();
            if (!string.Equals(alg, "dir", StringComparison.Ordinal) ||
                !string.Equals(enc, "A256GCM", StringComparison.Ordinal))
            {
                return false;
            }

            if (!Util.IsEmpty(_jweKeyId) &&
                (!headerDoc.RootElement.TryGetProperty("kid", out var kidProperty) ||
                 !string.Equals(kidProperty.GetString(), _jweKeyId, StringComparison.Ordinal)))
            {
                return false;
            }

            var aad = Encoding.ASCII.GetBytes(parts[0]);
            var iv = Base64UrlDecodeBytes(parts[2]);
            var ciphertext = Base64UrlDecodeBytes(parts[3]);
            var tag = Base64UrlDecodeBytes(parts[4]);

            var plaintext = new byte[ciphertext.Length];
            string payloadJson;
            try
            {
                using var aes = new AesGcm(_jweKey, 16);
                aes.Decrypt(iv, ciphertext, tag, plaintext, aad);
                payloadJson = Encoding.UTF8.GetString(plaintext);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }

            using var payloadDoc = JsonDocument.Parse(payloadJson);
            if (!payloadDoc.RootElement.TryGetProperty("sub", out var subProperty))
            {
                return false;
            }

            var sub = subProperty.GetString();
            if (Util.IsEmpty(sub))
            {
                return false;
            }

            idno = sub!.Trim();

            if (payloadDoc.RootElement.TryGetProperty("iat", out var iatProperty) &&
                long.TryParse(iatProperty.GetRawText().Trim('"'), out var iatUnix))
            {
                issuedAtUtc = DateTimeOffset.FromUnixTimeSeconds(iatUnix);
            }

            if (payloadDoc.RootElement.TryGetProperty("exp", out var expProperty) &&
                long.TryParse(expProperty.GetRawText().Trim('"'), out var expUnix))
            {
                expiresAtUtc = DateTimeOffset.FromUnixTimeSeconds(expUnix);
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static (byte[] JweKey, byte[] GraceKey) DeriveValidatedKeys(string? configuredSecret)
    {
        if (Util.IsEmpty(configuredSecret))
        {
            throw new InvalidOperationException(
                "Missing required configuration 'Jwe:Secret'. Please supply a secret of at least 32 bytes (256 bits) via environment variable or secret manager.");
        }

        var trimmed = configuredSecret!.Trim();
        byte[] rawKeyMaterial;

        if (trimmed.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                rawKeyMaterial = Convert.FromBase64String(trimmed["base64:".Length..]);
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException("Configuration 'Jwe:Secret' has invalid base64 format.", ex);
            }
        }
        else
        {
            rawKeyMaterial = Encoding.UTF8.GetBytes(trimmed);
        }

        try
        {
            if (rawKeyMaterial.Length < MinimumSecretBytes)
            {
                throw new InvalidOperationException(
                    $"Configuration 'Jwe:Secret' must be at least {MinimumSecretBytes} bytes (256 bits).");
            }

            var jweInfo = Encoding.ASCII.GetBytes(HkdfInfoContext);
            var graceInfo = Encoding.ASCII.GetBytes(GraceHkdfInfoContext);

            var jweKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, rawKeyMaterial, outputLength: 32, info: jweInfo);
            var graceKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, rawKeyMaterial, outputLength: 32, info: graceInfo);
            return (jweKey, graceKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawKeyMaterial);
        }
    }

    private static string GenerateOpaqueRefreshToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(RefreshTokenByteLength);
        return Base64UrlEncode(bytes);
    }

    private static bool IsValidOpaqueRefreshTokenFormat(string value)
    {
        // 32-byte Base64Url 編碼固定為 43 字元
        if (value.Length != 43)
        {
            return false;
        }

        foreach (var ch in value)
        {
            var valid = (ch >= 'A' && ch <= 'Z') ||
                        (ch >= 'a' && ch <= 'z') ||
                        (ch >= '0' && ch <= '9') ||
                        ch == '-' ||
                        ch == '_';
            if (!valid)
            {
                return false;
            }
        }

        try
        {
            return Base64UrlDecodeBytes(value).Length == RefreshTokenByteLength;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static int ComputeWholeMinutes(TimeSpan span)
    {
        return Math.Max(1, (int)Math.Ceiling(span.TotalMinutes));
    }

    private static string StripBearerPrefix(string headerValue)
    {
        return headerValue.Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase).Trim();
    }

    public static string ComputeTokenId(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim()));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    public static string GetTokenRedisKey(string tokenOrTokenId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenOrTokenId);
        var trimmed = tokenOrTokenId.Trim();
        var tokenId = IsTokenIdHex(trimmed) ? trimmed.ToLowerInvariant() : ComputeTokenId(trimmed);
        return GetTokenRedisKeyById(tokenId);
    }

    public static string GetRefreshRedisKey(string refreshHash)
    {
        return $"{RefreshTokenRedisKeyPrefix}{refreshHash.Trim()}";
    }

    public static string GetUsedRefreshRedisKey(string refreshHash)
    {
        return $"{UsedRefreshRedisKeyPrefix}{refreshHash.Trim()}";
    }

    public static string GetFamilyTokensKey(string familyId)
    {
        return $"{RefreshFamilyTokensRedisKeyPrefix}{familyId.Trim()}";
    }

    public static string GetFamilyRefreshesKey(string familyId)
    {
        return $"{RefreshFamilyRefreshesRedisKeyPrefix}{familyId.Trim()}";
    }

    public static string GetRefreshIdnoFamiliesKey(string idno)
    {
        return $"{RefreshIdnoFamiliesRedisKeyPrefix}{idno.Trim()}";
    }

    private static string GetTokenRedisKeyById(string tokenId)
    {
        return $"{TokenRedisKeyPrefix}{tokenId.Trim()}";
    }

    private static string GetTokenMetaRedisKey(string tokenId)
    {
        return $"{TokenMetaRedisKeyPrefix}{tokenId.Trim()}";
    }

    private static bool IsTokenIdHex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length != TokenIdHexLength)
        {
            return false;
        }

        foreach (var ch in value)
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

    private static string MaskTokenIdPreview(string tokenId)
    {
        if (tokenId.Length <= 16)
        {
            return tokenId;
        }

        return $"{tokenId[..8]}...{tokenId[^8..]}";
    }

    private static string GetIdnoTokensKey(string idno)
    {
        return $"{IdnoTokensRedisKeyPrefix}{idno.Trim()}";
    }

    private sealed class TokenIndexMetadata
    {
        public string Idno { get; set; } = string.Empty;
        public string MaskedToken { get; set; } = string.Empty;
        public DateTimeOffset? IssuedAtUtc { get; set; }
        public DateTimeOffset? ExpiresAtUtc { get; set; }
        public string? FamilyId { get; set; }
    }

    private static string MaskTokenPreview(string token)
    {
        if (token.Length <= 24)
        {
            return token;
        }

        return $"{token[..12]}...{token[^8..]}";
    }

    private static string Base64UrlEncode(byte[] value)
    {
        return Convert.ToBase64String(value)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string Base64UrlDecode(string value)
    {
        var padding = value.Length % 4;
        if (padding > 0)
        {
            value += new string('=', 4 - padding);
        }

        return Encoding.UTF8.GetString(Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/')));
    }

    private static byte[] Base64UrlDecodeBytes(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        var padding = normalized.Length % 4;
        if (padding > 0)
        {
            normalized += new string('=', 4 - padding);
        }

        return Convert.FromBase64String(normalized);
    }
}
