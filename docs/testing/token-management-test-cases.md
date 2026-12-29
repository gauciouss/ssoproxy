# Token 管理測試計畫與測試案例文件 (Test Plan & Test Cases)

> **Feature Slug：** `token-management`  
> **版本 / 日期：** `v1.2` / `2026-12-29`（拆分自 `2026-11-29-token-management-design.md`；新增 `UC-05` Header-to-Cookie 安全橋接測試案例與執行紀錄）  
> **狀態：** `已通過單元測試驗證 (Verified - 2026-12-29)`  
> **對應文件：**
> - 需求：[../requirements/token-management.md](../requirements/token-management.md)
> - SA：[../sa/token-management-sa.md](../sa/token-management-sa.md)
> - SD：[../sd/token-management-sd.md](../sd/token-management-sd.md)

---

## 1. 測試範圍與策略 (Test Scope & Strategy)

* **測試層級**：
  * [x] 單元測試（後端 `ssoproxy.Tests/TokenServiceTests.cs`：xUnit + 記憶體版 `InMemoryRedisDatabase`）
  * [x] 安全強化驗證（JWE Secret 長度、Base64 金鑰、GCM AAD 防竄改、KeyId 比對、SHA-256 `tokenId` 雜湊隔離）
  * [ ] 控制器 / BFF 單元測試（建議後續補齊 `MgrController` 與 `TokenApiController` 的錯誤碼映射測試）
  * [ ] 端對端手動 / 整合驗證（Docker Compose 雙節點 `ssoproxy` + `ssoproxymgr` + Redis Sentinel）
* **Mock / Stub 策略**：
  * `TokenServiceTests` 內建輕量級 `InMemoryRedisDatabase`（實作 `IRedisDatabase`），完整模擬 String / Set / Sorted Set / TTL 與手動即時過期（`ExpireStringImmediately`），無須連線真實 Redis 即可驗證索引維護與惰性清理行為。

---

## 2. 單元測試案例清單 (Unit Test Cases)

### 2.1 Token 管理核心功能測試（`ssoproxy.Tests/TokenServiceTests.cs`）

| 案例編號 | 對應需求 / 規則 | 測試類別與方法 (SUT) | 情境類型 | 前置條件與輸入 (Arrange / Act) | 預期結果 (Assert) | 對應測試檔案 | 狀態 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `TC-01` | `REQ-01` / `AC-01` / `BR-01` | `TokenService.GetOnlineIdnosAsync` | 正常路徑（分頁） | 寫入 105 個不同 `idno` 的有效 Token；呼叫第 1 頁與第 2 頁（預設 `pageSize = 100`） | `TotalCount = 105`、`TotalPages = 2`；第 1 頁 100 筆、第 2 頁 5 筆且不重複 | `TokenServiceTests.cs` (`GetOnlineIdnosAsync_DefaultPageSize100_PaginatesAllActiveIdnos`) | ☑️ 已實作 |
| `TC-02` | `REQ-02` / `AC-03` / `BR-02` | `TokenService.GetOnlineIdnosAsync` | 正常路徑（篩選） | 寫入多個不同 `idno`（如 `Y789000130`、`A123456789`）；以小寫子字串關鍵字查詢 | 不區分大小寫命中符合的 `idno`，排除不相符項目 | `TokenServiceTests.cs` (`GetOnlineIdnosAsync_WithIdnoKeyword_FiltersCaseInsensitively`) | ☑️ 已實作 |
| `TC-03` | `REQ-03` / `AC-04` / `NFR-02` | `TokenService.RevokeTokensByIdnoAsync` | 正常路徑（整帳號撤銷） | 同一個 `idno` 寫入 2 筆 Token；呼叫 `RevokeTokensByIdnoAsync(idno)` | 回傳 `RevokedCount = 2`；兩筆 Token 呼叫 `ValidateTokenAsync` 立即失效；索引已清空且不再出現在線上名單 | `TokenServiceTests.cs` (`RevokeTokensByIdnoAsync_RemovesAllTokensAndInvalidatesValidation`) | ☑️ 已實作 |
| `TC-04` | `REQ-04` / `AC-05` / `BR-05` | `TokenService.RemoveTokenAsync` | 邊界條件（多裝置單筆撤銷） | 同一個 `idno` 寫入 2 筆 Token；先移除第 1 筆，再移除第 2 筆 | 移除第 1 筆後該 `idno` 仍保留於線上名單且有效數為 1；移除最後 1 筆後自 `active_idnos` 與 `idno` Set 完整清除 | `TokenServiceTests.cs` (`RemoveTokenAsync_UpdatesIndexAndRemovesIdnoOnlyWhenLastTokenRemoved`) | ☑️ 已實作 |
| `TC-05` | `REQ-01` / `AC-02` / `NFR-03` | `TokenService.GetOnlineIdnosAsync` | 邊界條件（過期清理） | 寫入 2 個 `idno` Token，使用 `ExpireStringImmediately` 讓其中 1 筆過期後查詢線上清單 | 過期 `idno` 被自動自索引清除，線上名單僅保留仍有效之 `idno` | `TokenServiceTests.cs` (`GetOnlineIdnosAsync_PrunesExpiredEntriesAutomatically`) | ☑️ 已實作 |
| `TC-06` | `UC-04` / `NFR-05` | `TokenService.AddTokenAsync` | 向後相容（更新既有 Token） | 對同一 Token 再次呼叫 `AddTokenAsync` 更新 `userJson` | Redis 內資料正確更新且維持索引一致性 | `TokenServiceTests.cs` (`AddTokenAsync_UpdatesExistingToken`) | ☑️ 已實作 |

### 2.2 JWE 密碼學與安全相容性回歸測試（`ssoproxy.Tests/TokenServiceTests.cs`）

| 案例編號 | 對應規則 | 測試類別與方法 (SUT) | 情境類型 | 預期結果 (Assert) | 對應測試檔案 | 狀態 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `TC-07` | `NFR-05` | `TokenService` 建構子 | 異常（缺少 Secret） | `Jwe:Secret` 為空時拋出 `InvalidOperationException` | `TokenServiceTests.cs` (`Constructor_WhenJweSecretMissing_ThrowsInvalidOperationException`) | ☑️ 已實作 |
| `TC-08` | `NFR-05` | `TokenService` 建構子 | 異常（Secret 過短） | `Jwe:Secret` 小於 32 bytes 時拋出 `InvalidOperationException` | `TokenServiceTests.cs` (`Constructor_WhenJweSecretShorterThan32Bytes_ThrowsInvalidOperationException`) | ☑️ 已實作 |
| `TC-09` | `NFR-05` | `TokenService.GenerateJweToken` / `CheckJWEToken` | 正常路徑（Base64 金鑰） | `base64:` 前綴 32-byte 金鑰可正確簽發並通過驗證 | `TokenServiceTests.cs` (`Constructor_WhenJweSecretIsValidBase64_GeneratesAndValidatesToken`) | ☑️ 已實作 |
| `TC-10` | 資安回歸 | `TokenService.CheckJWEToken` | 安全（Header 竄改） | 竄改 Protected Header 時因 AES-GCM AAD 驗證失敗回傳 `false` | `TokenServiceTests.cs` (`CheckJWEToken_WhenProtectedHeaderIsTampered_ReturnsFalseDueToGcmAad`) | ☑️ 已實作 |
| `TC-11` | 資安回歸 | `TokenService.CheckJWEToken` | 安全（KeyId 不符） | 簽發與驗證端 `Jwe:KeyId` 不同時回傳 `false` | `TokenServiceTests.cs` (`CheckJWEToken_WhenKeyIdMismatch_ReturnsFalse`) | ☑️ 已實作 |
| `TC-12` | `NFR-05` | `TokenService.GenerateJweToken` / `CheckJWEToken` | 正常路徑（簽發驗證往返） | 一般 Secret 簽發的 JWE Token 可被 `CheckJWEToken` 正確驗證通過 | `TokenServiceTests.cs` (`GenerateJweToken_ShouldBeAcceptedByCheckJWEToken`) | ☑️ 已實作 |

### 2.3 `UC-05` Header-to-Cookie 安全橋接測試（`HeaderToCookieBridgeMiddlewareTests.cs`、`TokenServiceTests.cs`）

| 案例編號 | 對應需求 / 規則 | 測試類別與方法 (SUT) | 情境類型 | 前置條件與輸入 (Arrange / Act) | 預期結果 (Assert) | 對應測試檔案 | 狀態 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `TC-16` | `UC-05` / `BR-08` | `GlobalDefenseMiddleware.InvokeAsync` | 正常路徑（整頁 Bearer 導覽） | `GET /etreasury/index`（`Host: test3.gd.com`、`Accept: text/html,application/xhtml+xml`、`Authorization: Bearer <token>`） | 寫入 `HttpOnly` `sso_token` Cookie（`Expires` 對齊 JWE 實際 `exp`）、`Cache-Control: no-store`、注入 `X-User-Info`、移除 `Authorization`，下游 `Request.Headers.Cookie` 含 `sso_token=<token>` | `HeaderToCookieBridgeMiddlewareTests.cs` (`TC16_InvokeAsync_BearerHtmlNavigationToTest3_BridgesHeaderToCookieAndForwards`) | ✅ 通過 |
| `TC-17` | `UC-05` / `BR-08` | `GlobalDefenseMiddleware.InvokeAsync` | 正常路徑（Android WebView） | `GET /etreasury/index`（`Accept: text/html`、`X-Requested-With: com.company.mobileapp`、`Authorization: Bearer <token>`） | 允許 WebView Package Header 並正確觸發 Header-to-Cookie 橋接寫入 `sso_token` | `HeaderToCookieBridgeMiddlewareTests.cs` (`TC17_InvokeAsync_AndroidWebViewPackageHeaderWithHtmlAccept_BridgesHeaderToCookie`) | ✅ 通過 |
| `TC-18` | `UC-05` / `BR-08` | `GlobalDefenseMiddleware.InvokeAsync` | 邊界條件（跨帳號殘留清理） | 請求含舊 `sso_token=stale-old; sso_refresh_token=other-user-refresh; theme=dark` 且帶新 `Authorization: Bearer <new-token>` | 回應下發刪除舊 `sso_refresh_token` 與寫入新 `sso_token`；下游 `Cookie` 保留 `theme=dark`、覆寫 `sso_token` 並完全剝離 `sso_refresh_token` | `HeaderToCookieBridgeMiddlewareTests.cs` (`TC18_InvokeAsync_BearerNavigationWithStaleCookies_DeletesRefreshAndRewritesAccessCookie`) | ✅ 通過 |
| `TC-19` | `UC-05` / `BR-08` | `GlobalDefenseMiddleware.ShouldBridgeBearerToCookie` | 安全防護（防誤觸 API / AJAX） | `GET /api/Mgr/tokens`、`Accept: application/json`、`Sec-Fetch-Mode: fetch`、`X-Requested-With: XMLHttpRequest`、`POST /etreasury/index`（5 組 `[Theory]`） | 驗證通過但**絕不**寫入 `Set-Cookie`，且不注入下游 `sso_token` Cookie | `HeaderToCookieBridgeMiddlewareTests.cs` (`TC19_InvokeAsync_ApiAjaxOrNonGetWithBearer_DoesNotBridgeToCookie`) | ✅ 通過 |
| `TC-20` | `UC-05` | `GlobalDefenseMiddleware.InvokeAsync` | 組態開關（關閉橋接） | 設定 `Security:EnableHeaderToCookieBridge = false`，以 `GET /etreasury/index`（`Accept: text/html`）帶有效 Bearer | 不寫入 `Set-Cookie`、不注入下游 `sso_token` Cookie，僅移除 `Authorization` 並注入 `X-User-Info` | `HeaderToCookieBridgeMiddlewareTests.cs` (`TC20_InvokeAsync_WhenBridgeDisabled_DoesNotSetCookieOrInjectDownstreamCookie`) | ✅ 通過 |
| `TC-21` | `UC-05` / `BR-07` | `GlobalDefenseMiddleware.InvokeAsync` | 異常（無效或過期 Bearer） | `GET /etreasury/index`（`Accept: text/html`）攜帶遭撤銷（`SSO-001`）或已過期（`SSO-003`）Bearer Token | 回傳 HTTP `401 Unauthorized` 與對應錯誤碼，禁止寫入任何 Cookie 亦不轉發下游 | `HeaderToCookieBridgeMiddlewareTests.cs` (`TC21_InvokeAsync_BearerHtmlNavigationWithInvalidOrExpiredToken_Returns401WithoutCookie`) | ✅ 通過 |
| `TC-22` | `UC-05` / `BR-08` | `GlobalDefenseMiddleware.InvokeAsync` | 安全強化（`__Host-` 前綴） | HTTPS + `Security:UseHostPrefixCookie = true`（無 `SsoCookieDomain`）導覽 `test3.gd.com` | 橋接寫入 `__Host-sso_token`（`Secure`、`HttpOnly`、`Path=/`）並同步改寫下游 `Cookie` 標頭 | `HeaderToCookieBridgeMiddlewareTests.cs` (`TC22_InvokeAsync_HttpsWithHostPrefixEnabled_BridgesToHostPrefixCookie`) | ✅ 通過 |
| `TC-23` | `UC-05` | `TokenService.TryGetTokenExpiryUtc` | 正常與異常邊界（效期解析） | 傳入有效 JWE（含與不含 `Bearer ` 前綴）、空字串與無效字串 | 有效 JWE 皆回傳 `true` 且過期時間與簽發相符；空字串或無效字串回傳 `false` | `TokenServiceTests.cs` (`TryGetTokenExpiryUtc_WithValidJweAndBearerPrefix_ReturnsTrueAndMatchesTokenExpiry`) | ✅ 通過 |
| `TC-24` | `UC-05` / `BR-07` | `TokenService` + `GlobalDefenseMiddleware` | 整合測試（端到端撤銷連動） | 簽發雙憑證 → Bearer 導覽 `test3.gd.com` 取得橋接 `sso_token` → `RevokeTokensByIdnoAsync` 撤銷 → 重試 Bearer 與橋接 Cookie | 撤銷後 Bearer 重試回 `401`（`SSO-001`），橋接之 `sso_token` Cookie 重試重導向 `/Home/SsoLogin` | `HeaderToCookieBridgeMiddlewareTests.cs` (`TC24_EndToEndBridgeWithRealTokenService_RevokedByIdnoImmediatelyRejectsBearerAndBridgedCookie`) | ✅ 通過 |

### 2.4 後續建議補充之單元測試案例（Backlog）

| 案例編號 | 對應需求 / 規則 | 測試目標 | 情境說明 | 狀態 |
| :--- | :--- | :--- | :--- | :--- |
| `TC-13` | `REQ-03` / `BR-03` / `ERR-01` | `MgrController.RevokeIdnoTokens` | 傳入 `null` 或空白 `idno` 時回傳 `GDExCode.InvalidInput` | ⬜ |
| `TC-14` | `REQ-04` / `BR-04` / `ERR-01` | `MgrController.RevokeSingleToken` | `TokenId` 與 `Token` 均為空時回傳 `GDExCode.InvalidInput`；優先使用 `TokenId` | ⬜ |
| `TC-15` | `ERR-01`~`ERR-04` | `TokenApiController.MapErrorResult` | 驗證 `GDException` 正確映射至 HTTP `400` / `401` / `503` / `500` | ⬜ |

---

## 3. 整合與端對端驗證案例 (Integration / E2E Cases)

| 案例編號 | 對應 AC | 操作步驟 | 預期結果（含 HTTP 狀態、Header、日誌） | 驗證狀態 |
| :--- | :--- | :--- | :--- | :--- |
| `E2E-01` | `AC-01` / `AC-03` | 登入 `ssoproxymgr` -> 開啟側邊欄「Token 管理」(`/Token`) -> 輸入 `idno` 關鍵字查詢與清除 | 預設每頁 100 筆載入成功；查詢與清除皆正常更新表格 | ⬜ |
| `E2E-02` | `AC-04` | 在 `ssoproxy` 節點 1 簽發使用者 Token -> 於 `ssoproxymgr` 點擊該 `idno`「強制過期」 -> 持原 Token 存取 `http://test1.gd.com:9999/`（經 F5 分派至雙節點） | 兩台 `ssoproxy` 節點皆立刻回傳 `[SSO_AUTH_FAIL]` 並導向 `/Home/SsoLogin` | ⬜ |
| `E2E-03` | `AC-05` / `AC-06` | 同一 `idno` 登入兩個裝置 -> 開啟「檢視」Modal 確認只顯示遮罩 Token -> 僅撤銷其中 1 筆 | 被撤銷裝置即時失效，另一裝置仍可正常瀏覽，且 Network 回應中無完整明文 JWE | ⬜ |
| `E2E-04` | `AC-07` | 以 `admin` 登入 `ssoproxymgr` -> 點擊 `admin` 列的「強制過期」 | 確認 Modal 顯示紅色警告提示「將同時使您目前的管理連線憑證失效」 | ⬜ |
| `E2E-05` | `UC-05` / `BR-07` / `BR-08` | 呼叫 `POST /api/auth/token` 取得有效 Token -> 以 `Authorization: Bearer <token>` 導向 `http://test3.gd.com/` -> 確認頁面載入後呼叫 `/api/auth/me` -> 於 `ssoproxymgr` `/Token` 強制撤銷後重新整理 `test3.gd.com` | 導向時 `ssoproxy` 下發 `Set-Cookie: sso_token` 並載入 `/etreasury/index`，`/api/auth/me` 回傳 `00-000`；後台撤銷後重新整理立即導回 `/Home/SsoLogin` | ⬜ |

---

## 4. 測試執行指令與紀錄 (Execution & Evidence)

```bash
# 執行 TokenService 單元測試
dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj --filter "FullyQualifiedName~TokenServiceTests"

# 執行全專案單元測試
dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj

# 驗證建置與程式碼格式
dotnet build ssoproxy/ssoproxy.csproj
dotnet build ssoproxymgr/ssoproxymgr.csproj
dotnet format ssoproxy/ssoproxy.csproj --verify-no-changes
```

* **測試實作檔案**：
  * [ssoproxy.Tests/TokenServiceTests.cs](../../ssoproxy.Tests/TokenServiceTests.cs)
  * [ssoproxy.Tests/HeaderToCookieBridgeMiddlewareTests.cs](../../ssoproxy.Tests/HeaderToCookieBridgeMiddlewareTests.cs)
* **最近執行結果**：
  * `2026-12-29`：執行 `dotnet test e:\workstation\ssoproxy\ssoproxy.Tests\ssoproxy.Tests.csproj`，全專案共 **163** 筆單元測試全數通過（通過 `163`、失敗 `0`、略過 `0`，包含 `TC-16` ~ `TC-24`）。
