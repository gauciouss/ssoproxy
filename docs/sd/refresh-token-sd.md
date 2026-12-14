# Refresh Token 與過期通知機制 系統設計文件 (System Design, SD)

> **Feature Slug：** `refresh-token`  
> **版本 / 日期：** `v1.0` / `2026-12-14`  
> **狀態：** `已定案 (Approved)`  
> **對應文件：**
> - 需求：[../requirements/refresh-token.md](../requirements/refresh-token.md)
> - SA：[../sa/refresh-token-sa.md](../sa/refresh-token-sa.md)
> - 測試案例：[../testing/refresh-token-test-cases.md](../testing/refresh-token-test-cases.md)
> - 專案架構規範：[../../DESIGN.md](../../DESIGN.md) / [../../CODING_GUIDELINE.md](../../CODING_GUIDELINE.md)

---

## 1. 設計方案選擇與取捨 (Design Decision)

| 方案 | 做法摘要 | 優缺點與取捨 | 結論 |
| :--- | :--- | :--- | :--- |
| **方案一 + 方案三 (3B)** | 短效 JWE Access Token（30m）+ 高熵不透明 Refresh Token（8h 固定上限）；一次性輪換（`GETDEL`）+ 10 秒寬限期 + Reuse Detection（僅吊銷 `familyId`）；API 回 `401 + SSO-003`，瀏覽器整頁採現場無感續期（3B）並剝離下游 Refresh Cookie。 | 兼具金融級安全（Token 隔離、輪換與重放偵測）、SPA/App 精細控制，以及 `target-web1/2/3` 免改即享無感續期。 | **選用** |
| 方案二 | 雙 Token 但 Refresh Token 固定不輪換。 | 無併發競態，但無法偵測 Refresh Token 外洩重放。 | 捨棄 |
| 方案三 (3A) | 瀏覽器整頁改採 `302 /Home/Refresh` 跳轉續期。 | Refresh Cookie `Path` 可鎖定，但整頁載入多一次 `302` 來回，且須額外處理靜態/SSR 跳轉閃爍。 | 捨棄 |
| 方案四 | 單一 Token 過期寬限期自刷新。 | 存取與刷新憑證未隔離，且瀏覽器清除過期 Cookie 後無法送出舊 Token。 | 捨棄 |

---

## 2. 模組架構與受影響檔案 (Component & File Layout)

遵循 `Controller -> Service -> Repository` 與自動 DI 慣例（`I{ClassName}`）：

| 專案 / 模組 | 檔案路徑 | 異動類型 | 職責說明 |
| :--- | :--- | :--- | :--- |
| `ssoproxy` | `ssoproxy/Repository/Redis/IRedisDatabase.cs` | 修改 | 新增 `KeyExpireAsync(string key, TimeSpan expiry)` 供主動刷新時縮短舊 Access Token TTL |
| `ssoproxy` | `ssoproxy/Repository/Redis/RedisDatabase.cs` | 修改 | 實作 `KeyExpireAsync`（呼叫 StackExchange.Redis `_db.KeyExpireAsync`） |
| `ssoproxy` | `ssoproxy/Models/LoginResult.cs` | 修改 | 擴充 `RefreshToken`、`RefreshExpiresInMinutes`、`RefreshExpiresAtUtc` 選填欄位 |
| `ssoproxy` | `ssoproxy/Models/RefreshTokenModels.cs` | 新增 | 定義 `RefreshTokenRequest`、`RefreshTokenResult`、`TokenPairResult` 與內部 Redis 序列化模型 |
| `ssoproxy` | `ssoproxy/Services/Auth/ITokenService.cs` | 修改 | 擴充 `IssueTokenPairAsync`、`RefreshTokenAsync`、`RevokeSessionByAccessTokenAsync`、`RevokeSessionByRefreshTokenAsync` |
| `ssoproxy` | `ssoproxy/Services/Auth/TokenService.cs` | 修改 | 拆解 JWE 過期與無效判定（拋出 `SsoProxyCode.TokenExpired`）、實作 Refresh 簽發/輪換/寬限期加密快取/Reuse Detection/`familyId` 吊銷 |
| `ssoproxy` | `ssoproxy/Services/Auth/LoginService.cs` | 修改 | 登入成功改呼叫 `IssueTokenPairAsync` 同時簽發 Access + Refresh Token（向下相容保留原有欄位） |
| `ssoproxy` | `ssoproxy/Services/Auth/SsoCookieHelper.cs` | 修改 | 新增 `sso_refresh_token` / `__Host-sso_refresh_token` 讀寫刪、下游 `Cookie` Header 剝離及 `sso_token` Header 重寫工具 |
| `ssoproxy` | `ssoproxy/Services/PathValidatorService.cs` | 修改 | 將 `/api/auth/token`、`/api/auth/refresh` 納入綠色通道（免前置 Access Token 驗證） |
| `ssoproxy` | `ssoproxy/Middleware/GlobalDefenseMiddleware.cs` | 修改 | 實作 API (`401 + SSO-003`) vs 瀏覽器整頁 (3B 現場續期) 分流、剝離下游 Refresh Cookie 與更新 SSR `Cookie` Header |
| `ssoproxy` | `ssoproxy/Controllers/AuthController.cs` | 修改 | 新增 `POST /api/auth/refresh`、`CreateToken` 回傳雙 Token、`Logout` 撤銷整條 `familyId`、`Me` 補齊 `GDException` 捕獲回 `401 + SSO-003` |
| `ssoproxy` | `ssoproxy/Controllers/HomeController.cs` | 修改 | `SubmitSsoLogin` 寫入雙 Cookie、`Logout` 一併撤銷 `familyId` 並刪除雙 Cookie |
| `ssoproxy` | `ssoproxy/appsettings.json` | 修改 | 新增 `Jwe:RefreshTokenExpiryMinutes`（預設 `480`）與 `Jwe:RefreshGraceWindowSeconds`（預設 `10`） |
| `ssoproxy.Tests` | `ssoproxy.Tests/TokenServiceTests.cs` 等 | 新增/修改 | 覆蓋 `TC-01` ~ `TC-22` 單元測試（使用 `Mock<IRedisDatabase>`） |

---

## 3. 資料模型與儲存設計 (Data & Cache Design)

### 3.1 資料庫 Schema（SQL Server）
無（本功能不新增 SQL 資料表，安全稽核由 NLog 結構化日誌留存）。

### 3.2 Redis Key 設計（遵循 `CODING_GUIDELINE.md` 命名規範）

`tokenId = lowercase(hex(SHA256(accessToken.Trim())))`（64 字元）  
`refreshHash = lowercase(hex(SHA256(refreshToken.Trim())))`（64 字元）  
`familyId = Guid.NewGuid().ToString("N")`（32 字元）

| 編號 | Key Pattern | Data Type | TTL | Value 格式與清理策略 |
| :--- | :--- | :--- | :--- | :--- |
| `DATA-01` | `ssoproxy:token:{tokenId}` | String | `min(AccessTTL, 剩餘 AbsoluteTTL)` | 使用者 JSON（`userJson`）；主動提前刷新時縮短 TTL 至 `min(剩餘 TTL, GraceWindowSeconds)`。 |
| `DATA-02` | `ssoproxy:token:meta:{tokenId}` | String | 與 `DATA-01` 一致 | JSON `TokenIndexMetadata`：於既有 `{ Idno, MaskedToken, IssuedAtUtc, ExpiresAtUtc }` 擴充選填 `FamilyId` 欄位，供單筆撤銷反查整條登入鏈。 |
| `DATA-03` | `ssoproxy:tokens:idno:{idno}` / `ssoproxy:tokens:active_idnos` | Set / ZSet | 同既有設計 | 維持既有線上管理索引，確保 `GET /api/Mgr/tokens` 與 `ssoproxymgr` 完全向下相容。 |
| `DATA-04` | `ssoproxy:refresh:{refreshHash}` | String | `AbsoluteExpiresAtUtc - UtcNow` | JSON `RefreshTokenRecord`：`{ Idno, UserJson, FamilyId, AccessTokenId, IssuedAtUtc, AbsoluteExpiresAtUtc }`。刷新時以 `GETDEL` 原子消耗。 |
| `DATA-05` | `ssoproxy:refresh:used:{refreshHash}` | String | `AbsoluteExpiresAtUtc - UtcNow` | JSON `UsedRefreshRecord`：`{ Idno, FamilyId, RotatedAtUtc, GraceUntilUtc, EncryptedGraceResult }`。其中 `EncryptedGraceResult` 使用獨立 HKDF subkey（info: `"ssoproxy-refresh-grace-v1"`）經 `AesGcm` 加密，避免於 Redis 明文存放新雙憑證。 |
| `DATA-06` | `ssoproxy:refresh:family:tokens:{familyId}`<br>`ssoproxy:refresh:family:refreshes:{familyId}` | Set / Set | `AbsoluteExpiresAtUtc - UtcNow` | 分別記錄該 `familyId` 下所有曾簽發之 `tokenId` 與 `refreshHash`（含已進入 `used` 者），供 Reuse Detection / `Logout` / 單筆撤銷以 $O(k)$ 整鏈刪除。 |
| `DATA-07` | `ssoproxy:refresh:idno:{idno}` | Set | 延長至 $\ge$ 該 `idno` 最大 `AbsoluteExpiresAtUtc` | 記錄該 `idno` 目前活躍之 `familyId`，供 `RevokeTokensByIdnoAsync` 全帳號清除。 |

### 3.3 介面與模型契約（C#）

```csharp
// ssoproxy/Repository/Redis/IRedisDatabase.cs
Task<bool> KeyExpireAsync(string key, TimeSpan expiry);

// ssoproxy/Models/RefreshTokenModels.cs
public sealed class RefreshTokenRequest
{
    public string? RefreshToken { get; set; }
}

public sealed class TokenPairResult
{
    public string AccessToken { get; set; } = string.Empty;
    public int AccessExpiresInMinutes { get; set; }
    public DateTimeOffset AccessExpiresAtUtc { get; set; }
    public string RefreshToken { get; set; } = string.Empty;
    public int RefreshExpiresInMinutes { get; set; }
    public DateTimeOffset RefreshExpiresAtUtc { get; set; }
    public string FamilyId { get; set; } = string.Empty;
    public string Idno { get; set; } = string.Empty;
    public string UserJson { get; set; } = string.Empty;
}

// ssoproxy/Services/Auth/ITokenService.cs
Task<TokenPairResult> IssueTokenPairAsync(string idno, string userJson);
Task<TokenPairResult> RefreshTokenAsync(string refreshToken);
Task<bool> RevokeSessionByAccessTokenAsync(string accessToken);
Task<bool> RevokeSessionByRefreshTokenAsync(string refreshToken);
```

### 3.4 原子輪換與寬限期演算法（`TokenService.RefreshTokenAsync`）

1. 使用 `Util.IsEmpty(refreshToken)` 檢查輸入，為空則拋出 `GDException(SsoProxyCode.InvalidToken)`。
2. 計算 `oldHash = ComputeTokenId(refreshToken)`，呼叫 `_redisDb.GetDeleteStringAsync("ssoproxy:refresh:" + oldHash)`：
   * **情境 A（搶佔成功，取回 `RefreshTokenRecord`）**：
     1. 檢核 `UtcNow < record.AbsoluteExpiresAtUtc`；若已到期，呼叫 `RevokeFamilyAsync(record.FamilyId, record.Idno)` 清理索引並拋出 `GDException(SsoProxyCode.TokenExpired)`。
     2. 計算剩餘上限 `remaining = record.AbsoluteExpiresAtUtc - UtcNow`，新 Access Token 效期取 `min(TimeSpan.FromMinutes(_tokenExpiryMinutes), remaining)`，新 Refresh Token TTL 取 `remaining`。
     3. 產生新 JWE Access Token 與 256-bit CSPRNG Base64Url Refresh Token，計算各自雜湊後寫入 `DATA-01`~`DATA-04`、`DATA-06`。
     4. 將新 `TokenPairResult` 以 `"ssoproxy-refresh-grace-v1"` 派生金鑰進行 `AES-256-GCM` 加密，寫入 `DATA-05`（`ssoproxy:refresh:used:{oldHash}`，`GraceUntilUtc = UtcNow.AddSeconds(_refreshGraceWindowSeconds)`）。
     5. 若 `record.AccessTokenId` 仍存在於 Redis，計算其剩餘 TTL，呼叫 `_redisDb.KeyExpireAsync` 縮短至 `min(現有 TTL, GraceWindowSeconds)`。
     6. 回傳新 `TokenPairResult`。
   * **情境 B（`GETDEL` 回傳 `null`）**：
     1. 查詢 `DATA-05`（`ssoproxy:refresh:used:{oldHash}`）；若未取到，進行最多 3 次、每次間隔 `30ms` 的短暫重試（等待跨節點搶佔者在步驟 A.4 完成寫入）。
     2. 若仍不存在：拋出 `GDException(SsoProxyCode.TokenExpired)`（或未命中任何紀錄之過期／無效錯誤，統一以 `TokenExpired` 或依格式判定，見第 6 節 `ERR-01` / `ERR-02`）。
     3. 若存在且 `UtcNow <= used.GraceUntilUtc`：解密 `EncryptedGraceResult` 並直接回傳該 `TokenPairResult`（記錄 `[SSO_REFRESH_GRACE_HIT]`）。
     4. 若存在且 `UtcNow > used.GraceUntilUtc`：判定為重放攻擊，呼叫 `RevokeFamilyAsync(used.FamilyId, used.Idno)` 立即吊銷該 `familyId` 所有 Access 與 Refresh Token，記錄 `[SSO_REFRESH_REUSE_DETECTED]`，並拋出 `GDException(SsoProxyCode.InvalidToken)`。

---

## 4. API 契約設計 (API Contracts)

> 以下所有 JSON 回應皆嚴格遵循 `gd.Core.ResponseEntity` 實際序列化格式（`body` 與 `header: { code, message, execTime }`）。

### `API-01`：`POST /api/auth` / `POST /api/auth/token`（對應 `UC-02`）
* **認證與中介軟體：** 列入 `PathValidatorService` 綠色通道，免前置 Token 驗證。
* **Request Body：** `{ "username": "...", "password": "..." }`
* **Response Header：** `Cache-Control: no-store`, `Pragma: no-cache`
* **Response Body（`200 OK`, `ResponseEntity`）：**
  ```json
  {
      "body": {
          "token": "<jwe-access-token>",
          "expiresInMinutes": 30,
          "refreshToken": "<opaque-refresh-token>",
          "refreshExpiresInMinutes": 480,
          "refreshExpiresAtUtc": "2026-12-15T07:51:30Z"
      },
      "header": {
          "code": "00-000",
          "message": "成功",
          "execTime": 12.45
      }
  }
  ```

### `API-02`：`POST /api/auth/refresh`（對應 `UC-03`、`UC-05`、`UC-06`）
* **認證與中介軟體：** 列入 `PathValidatorService` 綠色通道。
  * **Bearer 模式**（Body 含 `refreshToken` 且非空白）：免 CSRF 檢查。
  * **Cookie 模式**（Body 無 `refreshToken`，改讀 `sso_refresh_token` 或 `__Host-sso_refresh_token` Cookie）：**強制執行 `CookieCsrfValidator.IsSameOriginRequest`**，失敗回傳 `403 Forbidden` + `GDExCode.Forbidden`。
* **Request Body（Bearer 模式）：**
  ```json
  {
      "refreshToken": "<opaque-refresh-token>"
  }
  ```
* **Response Header：** `Cache-Control: no-store`, `Pragma: no-cache`（Cookie 模式另附雙 `Set-Cookie` 更新 `sso_token` 與 `sso_refresh_token`）
* **Response Body（Bearer 模式，`200 OK`）：**
  ```json
  {
      "body": {
          "token": "<new-jwe-access-token>",
          "expiresInMinutes": 30,
          "accessExpiresAtUtc": "2026-12-15T00:21:30Z",
          "refreshToken": "<new-opaque-refresh-token>",
          "refreshExpiresInMinutes": 450,
          "refreshExpiresAtUtc": "2026-12-15T07:51:30Z"
      },
      "header": {
          "code": "00-000",
          "message": "成功",
          "execTime": 8.12
      }
  }
  ```
* **Response Body（Cookie 模式，`200 OK`，不暴露明文 `refreshToken`）：**
  ```json
  {
      "body": {
          "expiresInMinutes": 30,
          "accessExpiresAtUtc": "2026-12-15T00:21:30Z",
          "refreshExpiresInMinutes": 450,
          "refreshExpiresAtUtc": "2026-12-15T07:51:30Z"
      },
      "header": {
          "code": "00-000",
          "message": "成功",
          "execTime": 8.12
      }
  }
  ```
* **失敗回應（`401 Unauthorized`）：** 回傳 `ResponseEntity`（`SSO-003` 或 `SSO-001`）；Cookie 模式下同步下發刪除雙憑證 Cookie。

### `API-03`：`GET /api/auth/Me`（對應 `UC-01`）
* **修正事項：** 原先未捕獲 `ITokenService.ValidateTokenAsync` 拋出之 `GDException`。需補齊 `try-catch (GDException ex)`：
  * 若為 `SsoProxyCode.TokenExpired`（`SSO-003`）或 `SsoProxyCode.InvalidToken`（`SSO-001`）：設定 `Response.StatusCode = 401` 並回傳對應 `ResponseEntity`。
  * 若缺少 `sso_token` 但帶有 `sso_refresh_token` Cookie：設定 `Response.StatusCode = 401` 並回傳 `ResponseEntity(null, SsoProxyCode.TokenExpired, execTime)`。

### `API-04`：`POST /api/auth/logout` 與 `POST /Logout`（對應 `UC-06`）
* `POST /api/auth/logout`：
  * 依序嘗試從 `Authorization: Bearer`、`sso_token` Cookie 或 `sso_refresh_token` Cookie 解析出對應工作階段，呼叫 `RevokeSessionByAccessTokenAsync` 或 `RevokeSessionByRefreshTokenAsync` 立即清除整條 `familyId`。
  * Cookie 模式同步刪除 `sso_token` 與 `sso_refresh_token`（含 `__Host-` 前綴）。
* `POST /Logout`（`HomeController`）：
  * 同步呼叫 `RevokeSessionByAccessTokenAsync` / `RevokeSessionByRefreshTokenAsync` 並刪除雙 Cookie 後重導向。

### `API-05`：`GlobalDefenseMiddleware` 分流與 3B 現場續期契約（對應 `UC-01`、`UC-04`）
* **請求分類判定（`IsApiOrAjaxRequest(HttpRequest)`）**：符合以下任一條件即視為 API / AJAX 請求：
  1. 請求帶有 `Authorization` 標頭（如 `Bearer ...`）；
  2. `Path` 以 `/api/` 開頭（不分大小寫）；
  3. HTTP Method 非 `GET`；
  4. `Accept` 標頭不含 `text/html`，或帶有 `X-Requested-With` / `Sec-Fetch-Mode: cors` / `fetch`。
* **分支處置：**
  * **API / AJAX 過期**（`ValidateTokenAsync` 拋 `TokenExpired`，或無 `sso_token` 但有 `sso_refresh_token` Cookie）：直接回傳 **`401 Unauthorized`** + JSON `ResponseEntity`（`header.code = "SSO-003"`）。
  * **API / AJAX 無效**（拋 `InvalidToken`）：直接回傳 **`401 Unauthorized`** + JSON `ResponseEntity`（`header.code = "SSO-001"`）；完全無憑證回 **`401`** + `99-003`。
  * **瀏覽器整頁導覽（非 API/AJAX 且採 Cookie 模式）**：
    * 遇 `TokenExpired` 或「無 `sso_token` 但有 `sso_refresh_token`」時，現場呼叫 `_tokenService.RefreshTokenAsync(refreshCookie)`：
      * **成功**：寫入新雙 `Set-Cookie`、`Cache-Control: no-store`、移除 `Authorization`、注入新 `X-User-Info`、**改寫 `Request.Headers.Cookie` 之 `sso_token` 為新值**、**剝離 `sso_refresh_token` / `__Host-sso_refresh_token`**，接續 `_next(context)`。
      * **失敗**：刪除雙 Cookie，執行 `302 Redirect` 至 `/Home/SsoLogin?returnUrl=...`。
  * **所有轉發下游之已驗證請求**：皆須剝離 `Authorization` 與 `sso_refresh_token` / `__Host-sso_refresh_token` Cookie。

---

## 5. 關鍵時序圖 (Sequence Diagram)

### `SEQ-01`：API / Bearer / AJAX 過期通知與顯式刷新

```mermaid
sequenceDiagram
    autonumber
    participant Client as Native App / SPA
    participant MW as GlobalDefenseMiddleware
    participant Ctrl as AuthController
    participant Svc as TokenService
    participant Redis as Redis Sentinel

    Client->>MW: GET /api/protected (過期 Access Token)
    MW->>Svc: ValidateTokenAsync(authHeader)
    Svc-->>MW: 拋出 GDException(SSO-003 TokenExpired)
    MW-->>Client: 401 Unauthorized + ResponseEntity(code="SSO-003")

    Client->>Ctrl: POST /api/auth/refresh (Refresh Token)
    Ctrl->>Svc: RefreshTokenAsync(refreshToken)
    Svc->>Redis: GETDEL ssoproxy:refresh:{oldHash}
    Redis-->>Svc: RefreshTokenRecord (有效)
    Svc->>Redis: 寫入新 Access / Refresh / Family / 加密 Used(10s Grace)
    Svc-->>Ctrl: TokenPairResult
    Ctrl-->>Client: 200 OK (新雙 Token 或 Set-Cookie, Cache-Control: no-store)
```

### `SEQ-02`：瀏覽器整頁導覽子模式 3B 現場無感續期

```mermaid
sequenceDiagram
    autonumber
    participant Browser as Browser
    participant MW as GlobalDefenseMiddleware
    participant Svc as TokenService
    participant Target as target-web3 (Nuxt SSR)

    Browser->>MW: GET /etreasury/index (Accept: text/html, Cookie: sso_refresh_token=R1)
    MW->>MW: 偵測缺少 sso_token (或過期) 且屬整頁導覽
    MW->>Svc: RefreshTokenAsync(R1)
    Svc-->>MW: TokenPairResult (A2, R2, userJson)
    MW->>MW: Response Set-Cookie(sso_token=A2, sso_refresh_token=R2) + no-store
    MW->>MW: 更新 Request Cookie(sso_token=A2) 且剝離 sso_refresh_token
    MW->>Target: 轉發請求 (帶 X-User-Info 與 Cookie: sso_token=A2，無 R1/R2)
    Target-->>Browser: 200 OK (HTML + Set-Cookie A2, R2)
```

### `SEQ-03`：併發寬限期與逾寬限期重放偵測（Reuse Detection）

```mermaid
sequenceDiagram
    autonumber
    participant R1 as Request 1 (先到)
    participant R2 as Request 2 (10s 內併發)
    participant Attacker as Request 3 (>10s 重放)
    participant Svc as TokenService
    participant Redis as Redis Sentinel

    R1->>Svc: RefreshTokenAsync(oldRefresh)
    Svc->>Redis: GETDEL ssoproxy:refresh:{oldHash}
    Redis-->>Svc: 成功取得 Record
    Svc->>Redis: 寫入新憑證 + ssoproxy:refresh:used:{oldHash} (grace=10s)
    Svc-->>R1: 回傳新憑證 (A2, R2)

    R2->>Svc: RefreshTokenAsync(oldRefresh)
    Svc->>Redis: GETDEL -> null; 查詢 used:{oldHash} (<= graceUntilUtc)
    Redis-->>Svc: 命中 GraceWindow
    Svc-->>R2: 解密回傳同一組 (A2, R2)

    Attacker->>Svc: RefreshTokenAsync(oldRefresh)
    Svc->>Redis: GETDEL -> null; 查詢 used:{oldHash} (> graceUntilUtc)
    Svc->>Redis: 刪除 familyId 下所有 Access 與 Refresh Token
    Svc-->>Attacker: 拋出 GDException(SSO-001 InvalidToken)
```

---

## 6. 例外處理、錯誤碼與日誌規範 (Errors & Observability)

* **例外拋出：** 一律使用 `GDException` + `SsoProxyCode` / `GDExCode`（禁止裸拋一般例外）；所有空值檢查優先呼叫 `gd.Util.Util.IsEmpty`。

| 編號 | Error Code | HTTP Status | 觸發條件 | 日誌前綴 / 等級 |
| :--- | :--- | :--- | :--- | :--- |
| `ERR-01` | `SsoProxyCode.TokenExpired` (`SSO-003`) | `401` (API) / 3B 或 `302` (整頁) | JWE 解密成功但 `UtcNow > exp`；或 API 缺少 `sso_token` 但有 `sso_refresh_token`；或 Refresh Token 已達 `AbsoluteExpiresAtUtc` | `[SSO_TOKEN_EXPIRED]` (`Info`) |
| `ERR-02` | `SsoProxyCode.InvalidToken` (`SSO-001`) | `401` (API) / `302` (整頁) | JWE 格式/解密失敗；JWE 未過期但 Redis 遺失（已登出/撤銷）；Refresh Token 格式無效或觸發 Reuse Detection | `[SSO_REFRESH_REUSE_DETECTED]` (`Warn`) / `[SSO_REFRESH_FAIL]` (`Warn`) |
| `ERR-03` | `GDExCode.Unauthorized` (`99-003`) | `401` (API) / `302` (整頁) | 完全未攜帶任何 Access 或 Refresh 憑證 | `[SSO_MISSING_TOKEN]` (`Info`) |
| `ERR-04` | `GDExCode.Forbidden` (`99-004`) | `403` | Cookie 模式呼叫 `POST /api/auth/refresh` 或 `logout` 未通過 `CookieCsrfValidator` | `[SSO_CSRF_BLOCKED]` (`Warn`) |
| `ERR-05` | `GDExCode.InvalidInput` (`99-001`) | `400` / `200` (依既有 Controller) | Bearer 模式 `POST /api/auth/refresh` 請求主體為空且無 Refresh Cookie | `[SSO_REFRESH_FAIL]` (`Warn`) |
| `ERR-06` | `SsoProxyCode.RedisConnectionError` (`SSO-006`) | `500` | Redis 讀寫、Lua/GETDEL 或連線異常 | `[SSO_REFRESH_ERROR]` (`Error`) |
| `ERR-07` | `SsoProxyCode.InvalidToken` (`SSO-001`) | `401` | 寬限期 `EncryptedGraceResult` 解密驗證失敗（視同異常憑證） | `[SSO_REFRESH_FAIL]` (`Error`) |

* **Profiler / Log 追蹤：** `TokenService`、`LoginService`、`AuthController`、`HomeController` 新增與修改之公開方法皆須以 `gd.Util.Profiler` 完成 `StartLog` / `StopLog` 三點式記錄。嚴格遵守 `CODING_GUIDELINE.md` 第 6.2 節：日誌可記錄遮罩或識別用 `tokenId` / `familyId` / `idno`，嚴禁記錄密碼、JWE Secret 或派生金鑰。

---

## 7. 設定變更與部署注意事項 (Configuration & Rollout)

* **`appsettings.json` 新增設定：**
  ```json
  "Jwe": {
      "Secret": "",
      "KeyId": "v1",
      "TokenExpiryMinutes": 30,
      "RefreshTokenExpiryMinutes": 480,
      "RefreshGraceWindowSeconds": 10
  }
  ```
* **`PathValidatorService` 綠色通道擴充：** `SsoLoginPaths` 新增 `"/api/auth/token"` 與 `"/api/auth/refresh"`，避免換發端點在 Access Token 過期時先被 Middleware 攔截。
* **升級相容性與回滾策略：**
  * 既有尚未過期（30 分鐘內）的舊版 Access Token 可能不含 `FamilyId` 欄位：`RevokeSingleTokenAsync` 與 `Logout` 採容錯處理（無 `FamilyId` 時僅刪除該筆 Access Token，不影響正常運作）。
  * 若須緊急停用 3B 自動續期，可將 `Jwe:RefreshTokenExpiryMinutes` 設為 `0` 或於異常排除前退回舊版映像，既有 JWE Access Token 格式完全相容不受影響。
