# Refresh Token 與過期通知機制 — 對話交接文件 (HANDOFF)

> **建立日期：** `2026-12-15`  
> **Feature Slug：** `refresh-token`  
> **目標模組：** `ssoproxy`（並對 `ssoproxymgr`、`target-web1`、`target-web2`、`target-web3` 維持向下相容）  
> **目前狀態：** 設計定案且規格文件（PRD / SA / SD / Test Cases）皆已產出，**尚未修改任何程式碼與測試檔**，可直接接手進入實作階段。

---

## 1. 交接摘要與目前進度

### 1.1 任務目標
為 `ssoproxy` 新增標準雙 Token（Access Token + Refresh Token）機制，並在原有 Access Token 過期時精確丟出 `SsoProxyCode.TokenExpired`（`"SSO-003"`）作為過期通知，同時兼顧原生 App / SPA（Bearer）與瀏覽器網頁（Cookie）的續期體驗與金融級安全性。

### 1.2 已完成產出
本次對話已完成方案比較、3 輪 `/grill-me` 設計深究，以及依 `doc-driven-dev` 流程產出以下 5 份文件（無程式碼異動）：

| 文件類型 | 檔案路徑 | 狀態 | 涵蓋內容摘要 |
| :--- | :--- | :--- | :--- |
| **PRD（功能需求）** | [docs/requirements/refresh-token.md](docs/requirements/refresh-token.md) | 已定案 | `REQ-01` ~ `REQ-07`、`AC-01` ~ `AC-12`、Goals / Non-Goals / Anti-Goals |
| **SA（系統分析）** | [docs/sa/refresh-token-sa.md](docs/sa/refresh-token-sa.md) | 已定案 | 系統邊界圖、`UC-01` ~ `UC-07`、Family 狀態圖、`BR-01` ~ `BR-12`、資安矩陣、`NFR-01` ~ `NFR-05` |
| **SD（系統設計）** | [docs/sd/refresh-token-sd.md](docs/sd/refresh-token-sd.md) | 已定案 | `DATA-01` ~ `DATA-07` Redis 模型、原子輪換演算法、`API-01` ~ `API-05`、`SEQ-01` ~ `SEQ-03`、`ERR-01` ~ `ERR-07` |
| **Test Cases** | [docs/testing/refresh-token-test-cases.md](docs/testing/refresh-token-test-cases.md) | 草稿（待實作） | `TC-01` ~ `TC-22` 單元測試（狀態皆為 `⬜`）、`E2E-01` ~ `E2E-05` 整合測試 |
| **文件總索引** | [docs/README.md](docs/README.md) | 已更新 | 新增 `refresh-token` 列（狀態：`已定案（待實作）`） |

---

## 2. 已定案設計決策（3 輪 `/grill-me` 共識）

| 決策項目 | 定案內容 |
| :--- | :--- |
| **整體架構方案** | 採用 **方案一（雙 Token + Refresh Token 輪換 + Reuse Detection）+ 方案三子模式 3B（Middleware 依請求分流）**。 |
| **過期錯誤碼歸屬** | 維持使用 `ssoproxy.Core.SsoProxyCode.TokenExpired`（`"SSO-003"`），**不動共用庫 `gd.Core.GDExCode`**。 |
| **API 過期 HTTP 回應** | API / Bearer / AJAX 過期時回傳 **`HTTP 401 Unauthorized`** + 標準 `ResponseEntity`（`header.code = "SSO-003"`）。 |
| **分流判定規則** | **API / AJAX**：帶 `Authorization: Bearer`、路徑 `/api/*`、非 `GET`、或非瀏覽器文件請求（`Accept` 不含 `text/html` 或具 `X-Requested-With` / `Sec-Fetch-Mode: cors` / `fetch`）→ 回 `401 + SSO-003`。<br>**瀏覽器整頁導覽**：`GET` + `Accept` 含 `text/html` + Cookie 驗證 → 走 **3B 現場無感續期**。 |
| **TTL 與上限策略** | Access Token 維持短效 JWE（預設 30 分鐘，`Jwe:TokenExpiryMinutes`）；Refresh Token 採 **純固定上限（Absolute TTL，預設 480 分鐘 / 8 小時，`Jwe:RefreshTokenExpiryMinutes`）**，每次輪換繼承同一 `AbsoluteExpiresAtUtc`，若剩餘上限不足 Access TTL 則截斷新 Access Token 效期。 |
| **輪換、寬限期與重放偵測** | Refresh Token 採 256-bit CSPRNG 隨機不透明字串，Redis 僅存 `SHA-256` 雜湊。輪換以 `GETDEL` 原子消耗舊值，並保留 **10 秒寬限期（`Jwe:RefreshGraceWindowSeconds`）**：寬限期內重送舊 Refresh Token 回傳同一組新憑證（防雙分頁與 SPA 併發誤殺）；超過寬限期重送則觸發 **Reuse Detection**，**僅吊銷該次登入鏈（`familyId`）** 的所有 Access / Refresh Token，不影響其他裝置。 |
| **Refresh API 契約** | `POST /api/auth/refresh`：Bearer 模式以扁平 JSON Body `{ "refreshToken": "..." }` 傳入並回傳新雙 Token；Cookie 模式讀取 `sso_refresh_token`（須通過 `CookieCsrfValidator` 同源檢核），以 `Set-Cookie` 更新雙 Cookie，**回應 Body 不暴露明文 `refreshToken`**。 |
| **管理與撤銷連動** | `Logout`、`RevokeSingleTokenAsync`、`RevokeTokensByIdnoAsync` 皆連帶撤銷對應 `familyId`（或全帳號）Refresh Token；`GET /api/Mgr/tokens` 回傳結構維持向下相容，不破壞 `ssoproxymgr`。 |

---

## 3. 現況盤點與實作關鍵注意事項（踩雷點）

實作時請務必留意以下 8 項現有程式碼行為與邊界條件：

1. **精確區分 JWE 過期 vs 無效 vs 已撤銷（`ssoproxy/Services/Auth/TokenService.cs`）**
   - 現況：`ValidateTokenAsync` 呼叫回傳 `bool` 的 `CheckJWEToken`，導致過期與竄改都拋 `InvalidToken`（`"SSO-001"`）。
   - 改造要求：利用 `TryReadTokenMetadata` 分三段判定：
     - 格式/解密/`kid`/`sub` 失敗 → 拋 `GDException(SsoProxyCode.InvalidToken)`（`"SSO-001"`）。
     - 解密成功且 `DateTimeOffset.UtcNow > expiresAtUtc` → **拋 `GDException(SsoProxyCode.TokenExpired)`（`"SSO-003"`）**。
     - 解密成功且未過期，但 Redis 查無鍵值（已登出或被管理員撤銷）→ 維持拋 `SsoProxyCode.InvalidToken`（避免被踢使用者拿去 refresh）。

2. **`AuthController.Me` 缺乏例外攔截（`ssoproxy/Controllers/AuthController.cs`）**
   - 現況：`GET /api/auth/Me` 呼叫 `_tokenService.ValidateTokenAsync(authHeader)` 未包裹 `try-catch (GDException)`。
   - 改造要求：補齊 `try-catch (GDException)`，遇 `TokenExpired` / `InvalidToken` 時設定 `Response.StatusCode = 401` 並回傳對應 `ResponseEntity`；若無 `sso_token` 但有 `sso_refresh_token` Cookie，同樣回傳 `401 + SSO-003`。

3. **綠色通道白名單缺漏（`ssoproxy/Services/PathValidatorService.cs`）**
   - 現況：`SsoLoginPaths` 目前僅放行 `/api/Token`，未包含 `/api/auth/token` 與 `/api/auth/refresh`。
   - 改造要求：將 `"/api/auth/token"` 與 `"/api/auth/refresh"` 加入 `SsoLoginPaths`，避免前端帶過期 Access Cookie 呼叫 `/api/auth/refresh` 時先被 `GlobalDefenseMiddleware` 攔截。

4. **瀏覽器自動丟棄過期 Access Cookie 邊界**
   - `sso_token` Cookie 設 30 分鐘過期後，瀏覽器於第 31 分鐘不會再送出 `sso_token`，只會送出 `sso_refresh_token`。
   - 處置：當請求無 `sso_token` 但存在 `sso_refresh_token` Cookie 時：
     - 瀏覽器整頁導覽 → 進入 **3B 現場自動續期**。
     - API / AJAX（例如 `target-web3` 呼叫 `/api/auth/Me`）→ 回傳 **`401` + `SsoProxyCode.TokenExpired`（`"SSO-003"`）**（而非 `99-003`）。

5. **子模式 3B 下游隔離與 Nuxt SSR 同步（`GlobalDefenseMiddleware.cs` & `SsoCookieHelper.cs`）**
   - 轉發 YARP 下游（`target-web1/2/3`）前，**無論是否觸發續期，皆須從 `Request.Headers.Cookie` 剝離 `sso_refresh_token` 與 `__Host-sso_refresh_token`**。
   - 3B 現場續期成功時，除了寫入回應 `Set-Cookie`（新雙 Cookie）與注入 `X-User-Info`、移除 `Authorization`，還必須**同步改寫當次 `Request.Headers.Cookie` 中的 `sso_token` 為新值**，確保 `target-web3` Nuxt SSR 同次請求呼叫 `/api/auth/me` 時直接拿到有效憑證。
   - 3B 現場續期失敗時，刪除雙 Cookie 並 `302 Redirect` 至 `/Home/SsoLogin?returnUrl=...`。

6. **主動提前刷新縮短舊 Access Token TTL**
   - 若在舊 Access Token 尚未過期前呼叫刷新，輪換成功後呼叫 `IRedisDatabase.KeyExpireAsync`（須於 `IRedisDatabase` / `RedisDatabase` 新增此方法）將舊 Access Token TTL 縮短至 `min(現有剩餘 TTL, RefreshGraceWindowSeconds)`，保護飛行中的並行 API 請求。
   - 登出、後台撤銷與 Reuse Detection 則**立即刪除**，不留寬限。

7. **寬限期加密快取與跨節點短重試**
   - `ssoproxy:refresh:used:{oldHash}` 中的 `EncryptedGraceResult` 使用獨立 HKDF info（`"ssoproxy-refresh-grace-v1"`）搭配 `AesGcm` 加密儲存 `TokenPairResult`，不在 Redis 留存明文憑證。
   - 當 `GETDEL` 回傳 `null` 時，若第一次查詢 `used:{oldHash}` 為空，做最多 3 次 × `30ms` 的短暫重試，避免與搶佔成功者的寫入時間差造成誤判。

8. **專案規範與契約一致性**
   - 所有 C# 縮排一律使用 **4 格空白（4 spaces）**，禁止 Tab 字元；中文註解使用**繁體中文**。
   - 公開方法強制使用 `gd.Util.Profiler` 三點式日誌（`StartLog` / `StopLog`），空值檢查優先呼叫 `gd.Util.Util.IsEmpty`，例外一律包裝為 `GDException`（不裸拋原生例外）。
   - `ResponseEntity` JSON 結構為 `{ "body": ..., "header": { "code": "...", "message": "...", "execTime": ... } }`（依 `gd/Core/ResponseEntity.cs`）。
   - 簽發、顯式刷新與 3B 自動續期回應一律加上 `Cache-Control: no-store` 與 `Pragma: no-cache`。

---

## 4. 建議實作順序與受影響檔案清單

建議依「基礎設施 → 模型與核心服務 → 中介軟體與端點 → 單元測試 → 文件狀態回填」順序推進：

1. **組態與 Redis 介面擴充**
   - `ssoproxy/appsettings.json`（新增 `Jwe:RefreshTokenExpiryMinutes = 480`、`Jwe:RefreshGraceWindowSeconds = 10`）
   - `ssoproxy/Repository/Redis/IRedisDatabase.cs`、`ssoproxy/Repository/Redis/RedisDatabase.cs`（新增 `KeyExpireAsync`）
2. **DTO 與模型**
   - `ssoproxy/Models/LoginResult.cs`（擴充 `RefreshToken`、`RefreshExpiresInMinutes`、`RefreshExpiresAtUtc`）
   - `ssoproxy/Models/RefreshTokenModels.cs`（新增 `RefreshTokenRequest`、`TokenPairResult` 與內部 Redis 紀錄模型）
3. **Token 核心服務與登入服務**
   - `ssoproxy/Services/Auth/ITokenService.cs`、`ssoproxy/Services/Auth/TokenService.cs`（細分 `TokenExpired` 判定、實作 `IssueTokenPairAsync` / `RefreshTokenAsync` / `RevokeSessionBy*Async` / `RevokeFamilyAsync`，並更新 `RevokeSingleTokenAsync`、`RevokeTokensByIdnoAsync`、`TokenIndexMetadata`）
   - `ssoproxy/Services/Auth/LoginService.cs`（改為呼叫 `IssueTokenPairAsync`）
4. **Cookie 工具與綠色通道**
   - `ssoproxy/Services/Auth/SsoCookieHelper.cs`（新增 `sso_refresh_token` / `__Host-sso_refresh_token` 讀寫刪、下游 Cookie 剝離、請求 `sso_token` Cookie Header 改寫）
   - `ssoproxy/Services/PathValidatorService.cs`（加入 `/api/auth/token`、`/api/auth/refresh`）
5. **Middleware 與 Controllers**
   - `ssoproxy/Middleware/GlobalDefenseMiddleware.cs`（嚴格分流 `401 + SSO-003` vs 3B 現場無感續期、下游剝離 Refresh Cookie）
   - `ssoproxy/Controllers/AuthController.cs`（新增 `POST /api/auth/refresh`、`CreateToken` 回傳雙 Token、`Me` 捕獲 `GDException`、`Logout` 撤銷整鏈與雙 Cookie）
   - `ssoproxy/Controllers/HomeController.cs`（`SubmitSsoLogin` 寫入雙 Cookie、`Logout` 撤銷整鏈與雙 Cookie）
6. **單元測試（`ssoproxy.Tests`）**
   - 依 [docs/testing/refresh-token-test-cases.md](docs/testing/refresh-token-test-cases.md) 實作 `TC-01` ~ `TC-22`（Mock `IRedisDatabase`，不連實體 Redis / SQL）。
7. **驗證與文件狀態同步**
   - 執行建置與測試通過後，更新 `docs/testing/refresh-token-test-cases.md` 各案狀態（`✅`）與執行摘要，並將 `docs/README.md` 的 `refresh-token` 狀態更新為 `已實作`。

---

## 5. 驗證指令參考

```powershell
# 建置整個解決方案
dotnet build sso.sln

# 執行完整後端單元測試
dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj

# 僅執行 Refresh Token 相關測試
dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj --filter "FullyQualifiedName~Refresh"
```
