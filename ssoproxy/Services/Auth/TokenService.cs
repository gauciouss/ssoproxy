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
/// 負責處理 token 的驗證、儲存、線上索引維護、查詢與強制過期移除邏輯。
/// </summary>
public class TokenService : ITokenService
{
    /// <summary>
    /// Redis 中用於儲存有效 idno 的 key。
    /// </summary>
    public const string ActiveIdnosRedisKey = "ssoproxy:tokens:active_idnos";

    /// <summary>
    ///  Redis 中 idno 所對應的 key prefix，後面會接上 idno
    /// </summary>
    public const string IdnoTokensRedisKeyPrefix = "ssoproxy:tokens:idno:";

    /// <summary>
    /// Redis 中 token 所對應的 key prefix，後面會接上 token
    /// </summary>
    public const string TokenRedisKeyPrefix = "ssoproxy:token:";

    /// <summary>
    /// Redis 中 token 元數據所對應的 key prefix，後面會接上 token
    /// </summary>
    public const string TokenMetaRedisKeyPrefix = "ssoproxy:token:meta:";
    private const int DefaultPageSize = 100;
    private const int MaxPageSize = 200;
    private const int MinimumSecretBytes = 32;
    private const int TokenIdHexLength = 64;

    /// <summary>
    /// HKDF Info 定值
    /// </summary>
    private const string HkdfInfoContext = "ssoproxy-jwe-a256gcm-v1";

    private readonly IRedisDatabase _redisDb;

    /// <summary>
    /// token 過期時間(
    /// </summary>
    private readonly int _tokenExpiryMinutes = 30;
    private readonly byte[] _jweKey;
    private readonly string? _jweKeyId;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();

    public TokenService(IRedisDatabase redisDb, IConfiguration configuration)
    {
        _redisDb = redisDb ?? throw new ArgumentNullException(nameof(redisDb));
        ArgumentNullException.ThrowIfNull(configuration);

        var configuredExpiry = configuration.GetValue<int?>("Jwe:TokenExpiryMinutes")
            ?? configuration.GetValue<int?>("Jwe.TokenExpiryMinutes");
        if (configuredExpiry.HasValue && configuredExpiry.Value > 0)
        {
            _tokenExpiryMinutes = configuredExpiry.Value;
        }

        var configuredSecret = configuration["Jwe:Secret"] ?? configuration["Jwe.Secret"];
        _jweKey = DeriveValidatedJweKey(configuredSecret);

        var configuredKeyId = configuration["Jwe:KeyId"];
        _jweKeyId = Util.IsEmpty(configuredKeyId) ? null : configuredKeyId!.Trim();
    }

    /// <summary>
    /// 驗證 token 有效性
    /// </summary>
    /// <param name="authHeader"></param>
    /// <returns></returns>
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

        var token = authHeader!.Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase).Trim();
        _logger.Debug("[SSO_TOKEN_VALIDATION] Extracted token: {0}", token);
        if (Util.IsEmpty(token))
        {
            _logger.Info(profiler.StopLog("Empty extracted token. Input: {@Input}, Output: null"), inputParams);
            return null;
        }

        try
        {
            if (!CheckJWEToken(token))
            {
                throw new GDException(SsoProxyCode.InvalidToken);
            }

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
            _logger.Error(ex, profiler.StopLog("Token validation failed. Input: {@Input}"), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, profiler.StopLog("Redis error during token validation. Input: {@Input}"), inputParams);
            throw new GDException(SsoProxyCode.RedisConnectionError, ex);
        }
    }


    /// <summary>
    /// 新增 token 到 redis
    /// </summary>
    /// <param name="token"></param>
    /// <param name="userJson"></param>
    /// <param name="expiry"></param>
    /// <returns></returns>
    public async Task AddTokenAsync(string token, string userJson, TimeSpan? expiry = null)
    {
        var profiler = new Profiler(nameof(TokenService));
        var inputParams = new { Method = nameof(AddTokenAsync), Token = token, Expiry = expiry };
        _logger.Trace(profiler.StartLog("Adding token to Redis. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(token))
            {
                throw new GDException(GDExCode.InvalidInput);
            }

            if (userJson is null)
            {
                throw new GDException(GDExCode.InvalidInput);
            }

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
                    ExpiresAtUtc = expiresAtUtc
                });
                await _redisDb.SetStringAsync(GetTokenMetaRedisKey(tokenId), metaJson, effectiveExpiry);

                var idnoKey = GetIdnoTokensKey(idno);
                await _redisDb.SetAddAsync(idnoKey, tokenId, effectiveExpiry);

                var expiryUnix = (expiresAtUtc ?? DateTimeOffset.UtcNow.Add(effectiveExpiry)).ToUnixTimeSeconds();
                var existingScore = await _redisDb.SortedSetScoreAsync(ActiveIdnosRedisKey, idno);
                if (!existingScore.HasValue || expiryUnix > existingScore.Value)
                {
                    await _redisDb.SortedSetAddAsync(ActiveIdnosRedisKey, idno, expiryUnix);
                }
            }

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
            var removed = await _redisDb.RemoveAsync(GetTokenRedisKeyById(tokenId));
            await _redisDb.RemoveAsync(GetTokenMetaRedisKey(tokenId));

            if (TryReadTokenMetadata(token, out var idno, out _, out _) && !Util.IsEmpty(idno))
            {
                await CleanupIdnoIndexAfterTokenRemovalAsync(idno, tokenId);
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
            var now = DateTimeOffset.UtcNow;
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

            var result = new RevokeIdnoTokensResult
            {
                Idno = trimmedIdno,
                RevokedCount = revokedCount,
                RevokedAtUtc = DateTimeOffset.UtcNow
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
        var tokenId = IsTokenIdHex(trimmedInput) ? trimmedInput.ToLowerInvariant() : (Util.IsEmpty(trimmedInput) ? string.Empty : ComputeTokenId(trimmedInput));
        var inputParams = new { Method = nameof(RevokeSingleTokenAsync), TokenId = tokenId };
        _logger.Trace(profiler.StartLog("Revoking single token. Input: {@Input}"), inputParams);

        try
        {
            if (Util.IsEmpty(trimmedInput))
            {
                throw new GDException(GDExCode.InvalidInput);
            }

            string? idno = null;
            var metaJson = await _redisDb.GetStringAsync(GetTokenMetaRedisKey(tokenId));
            if (!Util.IsEmpty(metaJson))
            {
                try
                {
                    var meta = JsonSerializer.Deserialize<TokenIndexMetadata>(metaJson!);
                    idno = meta?.Idno;
                }
                catch (JsonException)
                {
                    // 忽略損壞的中繼資料，繼續執行撤銷
                }
            }

            if (Util.IsEmpty(idno) && !IsTokenIdHex(trimmedInput) &&
                TryReadTokenMetadata(trimmedInput, out var parsedIdno, out _, out _))
            {
                idno = parsedIdno;
            }

            var removed = await _redisDb.RemoveAsync(GetTokenRedisKeyById(tokenId));
            await _redisDb.RemoveAsync(GetTokenMetaRedisKey(tokenId));

            if (!Util.IsEmpty(idno))
            {
                await CleanupIdnoIndexAfterTokenRemovalAsync(idno!, tokenId);
            }

            var result = new RevokeSingleTokenResult
            {
                Revoked = removed,
                RevokedAtUtc = DateTimeOffset.UtcNow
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
        var headerJson = Util.IsEmpty(_jweKeyId)
            ? JsonSerializer.Serialize(new { alg = "dir", enc = "A256GCM" })
            : JsonSerializer.Serialize(new { alg = "dir", enc = "A256GCM", kid = _jweKeyId });

        var payloadJson = JsonSerializer.Serialize(new
        {
            jti = Guid.NewGuid().ToString("N"),
            sub = idno[0],
            iat = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            exp = DateTimeOffset.UtcNow.AddMinutes(_tokenExpiryMinutes).ToUnixTimeSeconds()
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

        return DateTimeOffset.UtcNow <= expiresAtUtc.Value;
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

        var remainingTokenIds = await _redisDb.SetMembersAsync(idnoKey);
        var hasLiveToken = false;
        long maxExpiryUnix = 0;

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
                ? DateTimeOffset.UtcNow.Add(ttl.Value).ToUnixTimeSeconds()
                : DateTimeOffset.UtcNow.AddMinutes(_tokenExpiryMinutes).ToUnixTimeSeconds();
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

    private static byte[] DeriveValidatedJweKey(string? configuredSecret)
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

            var info = Encoding.ASCII.GetBytes(HkdfInfoContext);
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, rawKeyMaterial, outputLength: 32, info: info);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawKeyMaterial);
        }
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
