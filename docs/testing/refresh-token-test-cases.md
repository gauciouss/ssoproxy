# Refresh Token 與過期通知機制 測試計畫與測試案例文件 (Test Plan & Test Cases)

> **Feature Slug：** `refresh-token`  
> **版本 / 日期：** `v1.0` / `2026-12-14`  
> **狀態：** `已驗證 (Verified — 單元測試全數通過)`  
> **對應文件：**
> - 需求：[../requirements/refresh-token.md](../requirements/refresh-token.md)
> - SA：[../sa/refresh-token-sa.md](../sa/refresh-token-sa.md)
> - SD：[../sd/refresh-token-sd.md](../sd/refresh-token-sd.md)

---

## 1. 測試範圍與策略 (Test Scope & Strategy)

* **測試層級**：
  * [x] 單元測試（後端 `ssoproxy.Tests`：xUnit + 記憶體假物件）
  * [x] 整合 / API 測試（`GlobalDefenseMiddleware` + `AuthController` + `HomeController`）
  * [x] 安全與邊界測試（CSRF 防護、Cookie 剝離、Reuse Detection 單鏈吊銷、Absolute TTL 截斷、寬限期併發）
  * [ ] 手動 / E2E 驗證（Docker Compose 環境：`test1.gd.com:9999`、`test3.gd.com:9999`、`ssoproxymgr`）
* **Mock / Stub 策略**：
  * 單元測試嚴禁連線實體 Redis 或 SQL Server，全面以 `Mock<IRedisDatabase>`（或記憶體模擬 `GETDEL` / `Set` / `ZSet` / `KeyExpire` 狀態機）取代。
  * 測試僅使用測試專用假密鑰（32+ bytes 測試字串），不硬編碼正式環境憑證或 Secret。
  * 過期與寬限期測試透過產生已過期 JWE 或注入可控制之系統時間／到期時間戳驗證。

---

## 2. 單元測試案例清單 (Unit Test Cases)

| 案例編號 | 對應需求 / 規則 | 測試類別與方法 (SUT) | 情境類型 | 前置條件與輸入 (Arrange / Act) | 預期結果 (Assert) | 對應測試檔案 | 狀態 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `TC-01` | `REQ-01` / `AC-01` / `BR-01` / `ERR-01` | `TokenService.ValidateTokenAsync` | 異常 / 錯誤碼 | 傳入合法金鑰簽發但 `exp` 已過期的 JWE Bearer Token | 拋出 `GDException`，`ErrorCode == "SSO-003"`（`SsoProxyCode.TokenExpired`） | `ssoproxy.Tests/TokenServiceTests.cs` | ✅ |
| `TC-02` | `REQ-01` / `AC-02` / `BR-01` / `ERR-02` | `TokenService.ValidateTokenAsync` | 異常 / 安全 | 傳入遭竄改或格式錯誤之 JWE 字串 | 拋出 `GDException`，`ErrorCode == "SSO-001"`（`SsoProxyCode.InvalidToken`） | `ssoproxy.Tests/TokenServiceTests.cs` | ✅ |
| `TC-03` | `REQ-01` / `AC-02` / `BR-01` / `ERR-02` | `TokenService.ValidateTokenAsync` | 異常 / 安全 | 傳入尚未過期之合法 JWE，但 Redis 查無鍵值（已被登出或撤銷） | 拋出 `GDException`，`ErrorCode == "SSO-001"`（不誤拋 `SSO-003`） | `ssoproxy.Tests/TokenServiceTests.cs` | ✅ |
| `TC-04` | `REQ-02` / `AC-04` / `BR-04` | `TokenService.IssueTokenPairAsync` & `LoginService.AuthenticateAsync` | 正常路徑 | 帳號密碼驗證成功，執行登入簽發雙憑證 | 產生有效 JWE Access Token 與隨機 Refresh Token，Redis 寫入 `refresh:{hash}`、`family` Set 與 `idno` Set，並帶出固定 `RefreshExpiresAtUtc` | `ssoproxy.Tests/RefreshTokenServiceTests.cs` | ✅ |
| `TC-05` | `REQ-03` / `AC-05` / `BR-05` | `TokenService.RefreshTokenAsync` | 正常路徑 | 攜帶有效 Refresh Token 執行刷新，`GETDEL` 成功取回紀錄 | 回傳全新 Access Token 與全新 Refresh Token，舊 Refresh 進入 `used:{oldHash}`，新 Refresh 繼承原 `FamilyId` 與 `AbsoluteExpiresAtUtc` | `ssoproxy.Tests/RefreshTokenServiceTests.cs` | ✅ |
| `TC-06` | `REQ-03` / `AC-06` / `BR-04` | `TokenService.RefreshTokenAsync` | 邊界條件 | 距離 `AbsoluteExpiresAtUtc` 僅剩 10 分鐘（小於 Access 預設 30 分鐘）時執行刷新 | 新 Access Token 有效期限截斷至剩餘 10 分鐘，且 Redis TTL 不超過 `AbsoluteExpiresAtUtc` | `ssoproxy.Tests/RefreshTokenServiceTests.cs` | ✅ |
| `TC-07` | `REQ-03` / `BR-08` | `TokenService.RefreshTokenAsync` | 邊界條件 | 舊 Access Token 尚餘 25 分鐘時主動提前刷新 | 刷新成功後呼叫 `IRedisDatabase.KeyExpireAsync` 將舊 Access Token TTL 縮短至寬限期（10 秒） | `ssoproxy.Tests/RefreshTokenServiceTests.cs` | ✅ |
| `TC-08` | `REQ-05` / `AC-08` / `BR-06` | `TokenService.RefreshTokenAsync` | 併發 / 邊界 | 舊 Refresh Token 剛被消耗且尚在 10 秒寬限期內，第二個併發請求再次送出同一舊 Refresh Token | `GETDEL` 回 null 後讀取 `used:{oldHash}`，解密回傳與第一次完全相同的新雙憑證，且不觸發吊銷 | `ssoproxy.Tests/RefreshTokenServiceTests.cs` | ✅ |
| `TC-09` | `REQ-05` / `AC-09` / `BR-07` / `ERR-02` | `TokenService.RefreshTokenAsync` | 安全 / 重放偵測 | 舊 Refresh Token 在超過 10 秒寬限期後再次送出，同時同 `idno` 另有另一裝置 `FamilyId-B` | 觸發 Reuse Detection：刪除 `FamilyId-A` 所有 Access/Refresh Token 並拋出 `SSO-001`；`FamilyId-B` 維持有效 | `ssoproxy.Tests/RefreshTokenServiceTests.cs` | ✅ |
| `TC-10` | `REQ-02` / `AC-04` / `BR-04` / `ERR-01` | `TokenService.RefreshTokenAsync` | 邊界 / 錯誤碼 | Refresh Token 已達 `AbsoluteExpiresAtUtc` 上限（或已自然過期不存在） | 拒絕刷新並清理相關索引，拋出 `GDException(SsoProxyCode.TokenExpired)`（`SSO-003`） | `ssoproxy.Tests/RefreshTokenServiceTests.cs` | ✅ |
| `TC-11` | `REQ-01` / `AC-01` / `BR-02` | `GlobalDefenseMiddleware.InvokeAsync` | 分流 / API | `Authorization: Bearer <過期JWE>` 呼叫非白名單路徑 `/api/protected` | 不執行 302 重導向，回傳 HTTP `401` 與 `ResponseEntity`（`header.code == "SSO-003"`） | `ssoproxy.Tests/GlobalDefenseMiddlewareRefreshTests.cs` | ✅ |
| `TC-12` | `REQ-01` / `AC-03` / `BR-02` / `BR-03` | `GlobalDefenseMiddleware.InvokeAsync` | 分流 / AJAX | `GET /api/data`（或帶 `Accept: application/json`），缺少 `sso_token` Cookie 但帶有 `sso_refresh_token` Cookie | 不走 3B 自動續期，直接回傳 HTTP `401` 與 `ResponseEntity`（`header.code == "SSO-003"`） | `ssoproxy.Tests/GlobalDefenseMiddlewareRefreshTests.cs` | ✅ |
| `TC-13` | `REQ-01` / `BR-02` / `ERR-03` | `GlobalDefenseMiddleware.InvokeAsync` | 邊界 / 無憑證 | API 請求同時缺少 `Authorization`、`sso_token` 與 `sso_refresh_token` | 回傳 HTTP `401` 與 `ResponseEntity`（`header.code == "99-003"`） | `ssoproxy.Tests/GlobalDefenseMiddlewareRefreshTests.cs` | ✅ |
| `TC-14` | `REQ-04` / `AC-07` / `BR-09` | `GlobalDefenseMiddleware.InvokeAsync` | 正常路徑 (3B) | 瀏覽器 `GET /etreasury/index`（`Accept: text/html`），`sso_token` 已過期或缺失但有有效 `sso_refresh_token` | 現場完成續期：寫入新雙 `Set-Cookie`、設 `Cache-Control: no-store`、注入 `X-User-Info`、更新下游 `Cookie` 的 `sso_token`、剝離 `sso_refresh_token` 後呼叫 `_next` | `ssoproxy.Tests/GlobalDefenseMiddlewareRefreshTests.cs` | ✅ |
| `TC-15` | `REQ-04` / `BR-09` | `GlobalDefenseMiddleware.InvokeAsync` | 安全 / 隔離 | 瀏覽器攜帶有效 `sso_token` 與 `sso_refresh_token` 正常訪問下游網頁（未觸發續期） | 轉發至 `_next` 時 `Request.Headers.Cookie` 中已完全剝離 `sso_refresh_token` 與 `__Host-sso_refresh_token` | `ssoproxy.Tests/GlobalDefenseMiddlewareRefreshTests.cs` | ✅ |
| `TC-16` | `REQ-04` / `UC-04` | `GlobalDefenseMiddleware.InvokeAsync` | 異常 / 降級 | 瀏覽器整頁 `GET` 觸發 3B 續期，但 `RefreshTokenAsync` 失敗（過期或遭撤銷） | 清除瀏覽器 `sso_token` 與 `sso_refresh_token` Cookie，並 `302 Redirect` 至 `/Home/SsoLogin?returnUrl=...` | `ssoproxy.Tests/GlobalDefenseMiddlewareRefreshTests.cs` | ✅ |
| `TC-17` | `REQ-03` / `AC-05` / `BR-12` | `AuthController.Refresh` | 正常路徑 (Bearer) | `POST /api/auth/refresh` Body 帶 `{ "refreshToken": "..." }` | 回傳 `200 OK`、`ResponseEntity(00-000)` 含新 `token` 與新 `refreshToken`，且 Header 含 `Cache-Control: no-store` | `ssoproxy.Tests/AuthControllerRefreshTests.cs` | ✅ |
| `TC-18` | `REQ-06` / `AC-10` / `BR-10` | `AuthController.Refresh` | 安全 / Cookie | 同源請求 `POST /api/auth/refresh`（Body 無 `refreshToken`，帶 `sso_refresh_token` Cookie） | 回傳 `200 OK`、寫入雙 `Set-Cookie`、`Cache-Control: no-store`，且 JSON Body **不含** `refreshToken` 欄位 | `ssoproxy.Tests/AuthControllerRefreshTests.cs` | ✅ |
| `TC-19` | `REQ-06` / `AC-10` / `BR-10` / `ERR-04` | `AuthController.Refresh` | 安全 / CSRF | 跨站來源（`Origin: https://evil.example`）以 Cookie 呼叫 `POST /api/auth/refresh` | 回傳 HTTP `403` + `GDExCode.Forbidden`（`99-004`），且不呼叫 `RefreshTokenAsync` | `ssoproxy.Tests/AuthControllerRefreshTests.cs` | ✅ |
| `TC-20` | `REQ-01` / `AC-01` / `AC-03` | `AuthController.Me` | 異常 / 錯誤碼 | `GET /api/auth/Me` 遇過期 JWE 或無 `sso_token` 但有 `sso_refresh_token` | 捕獲 `GDException` 回傳 HTTP `401` + `ResponseEntity`（`header.code == "SSO-003"`） | `ssoproxy.Tests/AuthControllerRefreshTests.cs` | ✅ |
| `TC-21` | `REQ-07` / `AC-11` / `AC-12` / `BR-11` | `AuthController.Logout`, `HomeController.Logout`, `TokenService.Revoke*` | 撤銷連動 | 執行登出、單筆撤銷（`RevokeSingleTokenAsync`）或全帳號撤銷（`RevokeTokensByIdnoAsync`） | 對應 `familyId`（或全 `idno`）之 Refresh Token 立即被刪除，單筆撤銷不影響同帳號其他 `familyId` | `ssoproxy.Tests/RefreshTokenServiceTests.cs` | ✅ |
| `TC-22` | `NFR-03` / `ERR-06` | `TokenService.RefreshTokenAsync` | 基礎設施異常 | `IRedisDatabase` 拋出連線例外（`RedisConnectionException` 等） | 記錄錯誤並轉換為 `GDException(SsoProxyCode.RedisConnectionError)`（`SSO-006`），無裸拋原生例外 | `ssoproxy.Tests/RefreshTokenServiceTests.cs` | ✅ |

> 狀態標記：`⬜ 待實作` / `✅ 通過` / `❌ 失敗` / `⏭️ 略過`

---

## 3. 整合與端對端驗證案例 (Integration / E2E Cases)

| 案例編號 | 對應 AC | 操作步驟 | 預期結果（含 HTTP 狀態、Header、日誌） | 驗證狀態 |
| :--- | :--- | :--- | :--- | :--- |
| `E2E-01` | `AC-01`, `AC-05` | 於 Docker 環境呼叫 `POST /api/auth/token` 取得雙憑證，待 Access Token 過期後呼叫受保護 API，再以回傳之 `refreshToken` 呼叫 `POST /api/auth/refresh` | 過期請求回傳 `401` + `SSO-003`；刷新回傳 `200` + 新雙憑證；使用新 Access Token 請求成功 | ⬜ |
| `E2E-02` | `AC-07` | 登入 `http://test1.gd.com:9999/` 後模擬或等待 `sso_token` 過期（保留 `sso_refresh_token`），重新整理頁面 | `ssoproxy` 現場無感續期並回傳新雙 `Set-Cookie`，`target-web1` 正常渲染且未收到 `sso_refresh_token` | ⬜ |
| `E2E-03` | `AC-07` | 登入 `http://test3.gd.com:9999/`（Nuxt SSR）後待 `sso_token` 過期，執行瀏覽器整頁 `F5` 重新整理 | 3B 現場改寫請求 Cookie 後，Nuxt SSR 同次請求呼叫 `/api/auth/me` 成功取得使用者資料並正常渲染首頁 | ⬜ |
| `E2E-04` | `AC-08`, `AC-09` | 針對同一個 `refreshToken` 於 1 秒內並發送出 2 次 `POST /api/auth/refresh`；超過 10 秒後再重送同一把舊 `refreshToken` | 前兩次皆回傳相同新雙憑證；第 3 次逾寬限期重放回傳 `SSO-001` 並使該 `familyId` 整鏈失效 | ⬜ |
| `E2E-05` | `AC-11`, `AC-12` | 於 `ssoproxymgr` 執行「單筆強制過期」或「全帳號強制過期」後，嘗試以該工作階段之 `refreshToken` 呼叫 `POST /api/auth/refresh` | 刷新遭拒絕且瀏覽器重整時導回 `/Home/SsoLogin` | ⬜ |

---

## 4. 測試執行指令與紀錄 (Execution & Evidence)

```bash
# 後端單元測試
dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj

# 指定 Refresh Token 相關測試類別
dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj --filter "FullyQualifiedName~Refresh"
```

* **最近執行結果**：
  * 日期：`2026-12-15`
  * 執行環境：`.NET SDK 10.0.405`（`ssoproxy.Tests` 與 `ssoproxymgr` 建置皆成功，0 錯誤）
  * 執行範圍：完整 `ssoproxy.Tests` 套件（涵蓋 `TC-01` ~ `TC-22`，Refresh Token 篩選共 27 項測試執行全數通過）
  * 結果摘要：`Passed: 138, Failed: 0, Skipped: 0`（Refresh Token 專屬篩選：`Passed: 27, Failed: 0, Skipped: 0`）
