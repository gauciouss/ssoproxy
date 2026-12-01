# `ssoproxy` OWASP Top 10 (2021) 安全檢核報告

> [!CAUTION]
> **整體結論：目前無法通過 OWASP Top 10（2021）檢核。**
> `ssoproxy` 作為網路邊界防禦與單一登入閘道，目前存在多項 **Critical / High** 風險，包含可被偽造的來源 IP 白名單繞過驗證、管理 API 缺乏身分驗證、明文密碼與 JWE 金鑰／DataProtection 主金鑰外洩於程式庫、日誌明文記錄登入密碼與完整 Bearer Token、前端自產可繞過驗證碼、缺乏速率限制，以及 YARP 動態目標位址未驗證導致的 SSRF 風險。

---

## 總覽評分表（OWASP Top 10:2021）

| 類別 | 判定 | 風險等級 | 核心問題摘要 |
| :--- | :---: | :---: | :--- |
| **A01:2021** 權限控制失效 (Broken Access Control) | ❌ 未通過 | **Critical** | `X-Forwarded-For` 未驗證即信任並用於繞過驗證與保護管理 API、`BypassIP` 子字串比對、繞過路徑未清除 `X-User-Info`、Open Redirect、缺少 CSRF 防護 |
| **A02:2021** 加密機制失效 (Cryptographic Failures) | ⚠️ 程式層已修復 | **Low（部署層待補 TLS）** | 程式碼與設定檔硬編碼機密、明文 DataProtection XML、JWE GCM AAD／HKDF／`kid`、Cookie `Secure` 與 `ForwardedHeaders`/HSTS 皆已修復並通過驗證；尚餘正式部署層 TLS（MSSQL `TrustServerCertificate=False`、Redis `ssl=true`、F5/Nginx HTTPS 與 DataProtection X.509 憑證） |
| **A03:2021** 注入攻擊 (Injection) | ⚠️ 部分風險 | **Medium** | SQL 參數化查詢本身良好，但 `SecurityFilterMiddleware` 漏檢 JSON Body、黑名單 Regex 無 Timeout 具 ReDoS 風險、未過濾換行字元具 Log Injection 風險 |
| **A04:2021** 不安全設計 (Insecure Design) | ⚠️ 已修復（保留 `mode=dev` 模擬設定） | **Low（正式身分查詢待補）** | 伺服器端一次性 Redis CAPTCHA、全站與登入滑動視窗 Rate Limiting、Redis 登入失敗鎖定、`Publish` 單一交易、Redis `ZREVRANGE` 分頁下推與 `async` Logout 皆已修復並驗證；使用者身分資料改由 `.env` `mode=dev` 控管（非 `dev` 留白並標註 `TODO` 待正式環境接軌） |
| **A05:2021** 安全設定缺陷 (Security Misconfiguration) | ❌ 未通過 | **High** | `AllowedHosts: "*"`、缺少安全回應標頭（CSP/HSTS/XFO 等）、容器以 `root` 執行、`Development` 環境設定與 500 錯誤直接回傳 `ex.Message` |
| **A06:2021** 危險或過舊的元件 (Vulnerable & Outdated Components) | ❌ 未通過 | **Medium-High** | Bootstrap 5.1.0 含已知 XSS CVE（CVE-2024-6484 / CVE-2024-6531）；YARP 2.1.0、NLog 5.3.0、StackExchange.Redis 2.7.33、jQuery 3.6.0 均已過舊 |
| **A07:2021** 認證與驗證機制失效 (Identification & Auth Failures) | ❌ 未通過（部分修復） | **Critical** | 硬編碼弱密碼且明文比對、無暴力破解防護（登入鎖定已於 A04 補齊）、`/api/Mgr/tokens` 回傳未遮罩完整活體 Token；~~`/api/Auth/logout` 未清除 Cookie 與 Cookie Scope 過寬~~ ✅（2026-12-01 已修復） |
| **A08:2021** 軟體與資料完整性失效 (Software & Data Integrity Failures) | ❌ 未通過 | **High** | 外部 CDN CSS 未設 SRI（`integrity`）、Redis 反向代理設定快取缺乏簽章／完整性校驗、JWE Protected Header 未受 GCM AAD 保護 |
| **A09:2021** 安全記錄與監控失效 (Security Logging & Monitoring Failures) | ❌ 未通過 | **Critical** | `nlog.config` 預設 `Trace` 等級，加上 Middleware 與 Service 記錄明文表單密碼、完整 `Authorization` 標頭、完整 JWE Token 與使用者個資 |
| **A10:2021** 伺服器端請求偽造 (SSRF) | ❌ 未通過 | **High** | `/api/Mgr/publish` 未驗證 `destination.Address` 的協定、主機與網段，結合 A01 的 IP 繞過風險可將代理指向任意內部服務或中繼資料端點 |

---

## 逐項詳細發現與修復建議

### A01:2021 – Broken Access Control（Critical）

1. **未驗證信任代理即讀取 `X-Forwarded-For` / `X-Real-IP`，導致整站與管理 API 可被繞過**
   - **位置**：[HttpUtil.cs](file:///Users/davidho/workspace/ssoproxy/gd/Util/HttpUtil.cs#L17-L40)、[f5-ltm.conf](file:///Users/davidho/workspace/ssoproxy/f5-config/f5-ltm.conf#L23-L32)、[GlobalDefenseMiddleware.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Middleware/GlobalDefenseMiddleware.cs#L69-L77)、[BypassIpFilter.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Filters/BypassIpFilter.cs#L25-L33)、[MgrController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/MgrController.cs#L15)
   - **成因**：
     - `HttpUtil.GetClientIp()` 無條件取 `X-Forwarded-For` 第一個項目（或 `X-Real-IP`），未驗證 TCP 連線來源（`RemoteIpAddress`）是否屬於受信任的反向代理（F5 / Nginx）。
     - Nginx 使用 `proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;`，會把外部用戶端自帶的標頭保留在最前面，使 `GetClientIp()` 直接採用外部可偽造的值。
     - `GlobalDefenseMiddleware` 另以 `bypassIP!.IndexOf(clientIP) >= 0` 做**子字串比對**，而非精確 IP 或 CIDR 比對，可能誤放行其他 IP。
     - `MgrController`（組態發佈、線上 Token 查詢與強制踢除）**完全僅依賴 `BypassIpFilter`**，缺乏獨立的身分驗證（例如 mTLS、Signed Service Token 或專屬 API Key）。
   - **修復建議**：
     - 改用 ASP.NET Core 內建 `UseForwardedHeaders()` 並嚴格設定 `KnownProxies` / `KnownNetworks`（僅限 F5/Nginx IP），Nginx 端若位於最外層應直接傳遞 `$remote_addr` 或清空外來不可信標頭。
     - 將 `GlobalDefenseMiddleware` 的 `IndexOf` 改為精確 `IPAddress` / CIDR 比對，並移除或嚴格限制對一般業務路徑的 IP 繞過。
     - `MgrController` 應加入強身分驗證（如獨立的服務間 JWT / HMAC 簽章或 mTLS），不應單靠來源 IP 防護。

2. **繞過路徑與白名單未剝離外部傳入的 `X-User-Info` 標頭**
   - **位置**：[GlobalDefenseMiddleware.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Middleware/GlobalDefenseMiddleware.cs#L61-L77)
   - **成因**：`GlobalDefenseMiddleware` 只在驗證成功分支（第 120 行）覆寫 `X-User-Info`，但在 `IsBypassable` 或 `BypassIP` 直接放行時，未先執行 `context.Request.Headers.Remove("X-User-Info")`。若後端服務無條件信任 `X-User-Info`，外部請求在免驗證路徑上可偽造使用者身分標頭。
   - **修復建議**：在 `GlobalDefenseMiddleware.InvokeAsync` 入口處第一時間無條件移除用戶端帶入的 `X-User-Info`（以及任何內部信任標頭）。

3. **路徑白名單檢查缺少路徑正規化與 Regex 寫法缺陷**
   - **位置**：[PathValidatorService.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Services/PathValidatorService.cs#L30-L54)、[appsettings.json](file:///Users/davidho/workspace/ssoproxy/ssoproxy/appsettings.json#L19-L23)
   - **成因**：
     - `StaticAssetPrefixes`（`/css/`、`/js/`、`/lib/`）僅以 `StartsWith` 檢查原始 `requestPath`，未先正規化 `..` 或編碼路徑段，可能因前後端路徑解析差異造成驗證繞過。
     - 副檔名規則 `\.(fx|css|js|png|jpg|jpeg|gif|ico)$` 會放行任何以靜態副檔名結尾的路徑，若後端有寬鬆路由或 path parameter 行為，可能導致授權繞過。
     - `^/*/health$` 與 `^/*/public/.*$` 在正則中 `/*` 代表「零或多個 `/`」，並非萬用路徑段，與註解意圖不符。
   - **修復建議**：先拒絕含 `..` / `%2e` / `%2f` 等異常路徑段的請求，將白名單改為精確路由前綴或嚴格路徑模式，避免以全域副檔名規則放行所有後端路由。

4. **Open Redirect（開放重導向）**
   - **位置**：[HomeController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/HomeController.cs#L99-L118)
   - **成因**：`NormalizeReturnUrl()` 僅排除 `http://` 與 `https://`，但允許以 `//` 或 `/\` 開頭的 protocol-relative URL，登入或登出後可能將使用者導向外部惡意網域。
   - **修復建議**：直接使用 ASP.NET Core 內建 `Url.IsLocalUrl(returnUrl)` 進行驗證，不符時一律退回 `"/"`。

5. **登入／登出表單缺少 Anti-CSRF 防護**
   - **位置**：[HomeController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/HomeController.cs#L46-L47)、[HomeController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/HomeController.cs#L146-L147)、[SsoLogin.cshtml](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Views/Home/SsoLogin.cshtml#L21)
   - **成因**：POST 表單與對應 Action 未加上 `@Html.AntiForgeryToken()` 與 `[ValidateAntiForgeryToken]`，易受 Login / Logout CSRF 影響。
   - **修復建議**：於 MVC POST Action 加上 `[ValidateAntiForgeryToken]` 並於表單加入 Anti-Forgery Token；針對 Cookie 驗證的 API 端點驗證 `Origin` / `Referer` 或要求自訂標頭。

---

### A02:2021 – Cryptographic Failures（⚠️ 程式層已修復，尚餘部署層 TLS 設定｜2026-11-30 重驗）

> [!NOTE]
> **2026-11-30 修復與驗證摘要**：程式碼層 4 項缺失皆已修復，且 `dotnet test`（36/36 通過，含 5 項 A02 專屬密碼學測試）、`ssoproxy` / `ssoproxymgr` 建置、靜態掃描與 `git ls-files ssoproxy/keys .env` 均驗證通過；僅保留正式環境部署層 TLS／憑證收斂項。

1. **✅ 已修復 — 金鑰與資料庫／Redis 密碼寫死於程式碼與設定檔**
   - **位置**：[TokenService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/TokenService.cs#L18-L46)、[LoginService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/LoginService.cs#L13-L29)、[ssoproxy/appsettings.json](file:///e:/workstation/ssoproxy/ssoproxy/appsettings.json#L10-L31)、[ssoproxymgr/appsettings.json](file:///e:/workstation/ssoproxy/ssoproxymgr/appsettings.json#L3-L5)、[docker-compose.yml](file:///e:/workstation/ssoproxy/docker-compose.yml#L37-L38)、[.env.example](file:///e:/workstation/ssoproxy/.env.example)
   - **修復結果**：
     - 已移除 `TokenService`、`LoginService`、`ssoproxy/appsettings.json` 與 `ssoproxymgr/appsettings.json` 中所有硬編碼 `Jwe:Secret` 與明文 DB／Redis 密碼。
     - `TokenService` 強制檢查 `Jwe:Secret` 須 ≥ 32 bytes（256-bit，支援 `base64:` 與 UTF-8），並於 [Program.cs](file:///e:/workstation/ssoproxy/ssoproxy/Program.cs#L131) 啟動時執行 Fail-Fast 檢核。
     - `ssoproxymgr` 改由 `.env`／環境變數注入 DB 連線資訊；`.env` 已自 Git 索引移除追蹤。

2. **✅ 已修復 — 未加密的 ASP.NET Core Data Protection 主金鑰進入版本控制**
   - **位置**：[.gitignore](file:///e:/workstation/ssoproxy/.gitignore#L4-L8)、[Program.cs](file:///e:/workstation/ssoproxy/ssoproxy/Program.cs#L50-L69)
   - **修復結果**：
     - 已刪除 `ssoproxy/keys/key-94f50bb0-168f-4129-9513-433702295d20.xml` 並完成 Git 取消追蹤（`git ls-files ssoproxy/keys .env` 驗證為空）。
     - 已將 `ssoproxy/keys/`、`**/keys/*.xml`、`.env` 加入 `.gitignore`。
     - [Program.cs](file:///e:/workstation/ssoproxy/ssoproxy/Program.cs#L50-L69) 已顯式配置 `AddDataProtection().SetApplicationName("ssoproxy").PersistKeysToFileSystem(...)`，並支援透過 `DataProtection:CertificatePath` / `CertificatePassword` 以 X.509 憑證加密靜態金鑰（正式環境部署時掛載憑證即可啟用）。

3. **✅ 已修復 — JWE AES-GCM 缺少 AAD（Header 未受完整性保護）與簡陋金鑰衍生**
   - **位置**：[TokenService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/TokenService.cs#L342-L378)、[TokenService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/TokenService.cs#L537-L645)、[TokenServiceTests.cs](file:///e:/workstation/ssoproxy/ssoproxy.Tests/TokenServiceTests.cs#L30-L92)
   - **修復結果**：
     - 依 RFC 7516 將 `Encoding.ASCII.GetBytes(encodedHeader)` 作為 `associatedData`（AAD）傳入 `AesGcm.Encrypt` / `AesGcm.Decrypt`，並經單元測試驗證竄改 Protected Header 會即刻驗證失敗。
     - 改採 `HKDF.DeriveKey`（SHA-256）衍生 256-bit AES-GCM 金鑰、支援 `Jwe:KeyId`（`kid`）校驗，並於 `finally` 呼叫 `CryptographicOperations.ZeroMemory` 清除記憶體中的敏感位元組。

4. **⚠️ 程式層已修復／部署層待補 — 傳輸層保護不足與 Cookie `Secure` 旗標未強制**
   - **位置**：[HomeController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/HomeController.cs#L84-L185)、[Program.cs](file:///e:/workstation/ssoproxy/ssoproxy/Program.cs#L71-L156)、[docker-compose.yml](file:///e:/workstation/ssoproxy/docker-compose.yml#L41-L124)
   - **已修復（程式層）**：
     - 已移除將活體 Token 寫入 Cookie 的 `TempData["Token"]`。
     - `HomeController` 登入寫入與登出刪除皆改用 `ShouldUseSecureCookie()`（正式環境預設強制 `Secure = true`）。
     - [Program.cs](file:///e:/workstation/ssoproxy/ssoproxy/Program.cs#L71-L156) 已啟用 `UseForwardedHeaders()`（限 `Security:TrustedProxies`）與正式環境 `UseHsts()` / `UseHttpsRedirection()`。
   - **待補項目（正式環境部署層）**：
     - [docker-compose.yml](file:///e:/workstation/ssoproxy/docker-compose.yml#L41)（第 41、82、124 行）目前為本地 PoC 設定，仍使用 `TrustServerCertificate=True` 且 Redis 尚未啟用 `ssl=true`，F5/Nginx（[f5-ltm.conf](file:///e:/workstation/ssoproxy/f5-config/f5-ltm.conf)）亦尚未終止 HTTPS；正式環境需啟用受信任憑證之 MSSQL/Redis TLS、HTTPS 終止與 DataProtection X.509 憑證。

---

### A03:2021 – Injection（Medium）

1. **SQL 參數化基礎良好，但輸入過濾器存在盲區與 ReDoS 風險**
   - **位置**：[SecurityFilterMiddleware.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Middleware/SecurityFilterMiddleware.cs#L76-L99)、[SqlInjectionGuard.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Repository/SqlInjectionGuard.cs#L11-L16)
   - **成因**：
     - [ReverseProxyConfigDao.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Repository/Proxy/ReverseProxyConfigDao.cs) 與 [DaoTemplate.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Repository/DaoTemplate.cs) 均已使用參數化查詢（`DbParameter`），這是正確的 SQL Injection 根治方式。
     - 但 `SecurityFilterMiddleware` 僅檢查 `HasFormContentType`，完全未檢視 `application/json` Body；且 `SqlInjectionGuard` 使用含 `.*` 的黑名單 Regex（且未設 `TimeSpan` timeout），除具 ReDoS 風險外，也容易對正常長標頭／正常英文內容造成誤殺。
     - [PathValidatorService.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Services/PathValidatorService.cs#L31) 編譯組態 Regex 亦未設 timeout。
   - **修復建議**：以強型別輸入白名單驗證與全參數化查詢為主力，所有 `Regex` 務必設定明確 `matchTimeout`（例如 `TimeSpan.FromMilliseconds(100)`），避免以 `.*` 黑名單 Regex 充當全域 WAF。

2. **日誌注入（Log Injection / CRLF Forging）**
   - **位置**：[GlobalDefenseMiddleware.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Middleware/GlobalDefenseMiddleware.cs#L95)、[HomeController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/HomeController.cs#L50)
   - **成因**：未清理的 `returnUrl`、`username` 等輸入直接輸出至純文字日誌（`plainFile` / `console`），含換行字元時可偽造日誌紀錄。
   - **修復建議**：僅保留結構化 JSON 日誌，並對寫入純文字日誌的使用者輸入移除 `\r`、`\n` 等控制字元。

---

### A04:2021 – Insecure Design（⚠️ 已修復，保留 `mode=dev` 模擬分支待正式環境接軌｜2026-12-01 重驗）

> [!NOTE]
> **2026-12-01 修復與驗證摘要**：A04 三大類缺失皆已完成修復並通過 `dotnet build`、`dotnet format` 與 `dotnet test`（44/44 通過，含 8 項 A04 專屬單元測試）；模擬使用者資料已依需求改為透過 `.env` 的 `mode=dev` 控管，非 `dev` 模式留白並標註 `TODO`。

1. **✅ 已修復 — 伺服器端一次性圖形驗證碼（取代前端產生與隱藏欄位比對）**
   - **位置**：[ICaptchaService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/ICaptchaService.cs)、[CaptchaService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/CaptchaService.cs)、[HomeController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/HomeController.cs#L49-L90)、[SsoLogin.cshtml](file:///e:/workstation/ssoproxy/ssoproxy/Views/Home/SsoLogin.cshtml)、[PathValidatorService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/PathValidatorService.cs#L10-L18)
   - **修復結果**：
     - 改由伺服器端使用 `RandomNumberGenerator` 產生驗證碼與 SVG 圖片，答案僅存於 Redis（`ssoproxy:captcha:{captchaId}`，預設 TTL 180 秒）。
     - 移除前端 `Math.random()` 與 `<input type="hidden" name="captchaValue">`，表單改傳 `captchaId`；點擊驗證碼圖片向 `GET /Home/Captcha`（`Cache-Control: no-store`）即時換新。
     - `ValidateAndConsumeAsync` 採單次有效機制（無論驗證成敗皆立即自 Redis 刪除）並以 `CryptographicOperations.FixedTimeEquals` 比對。

2. **✅ 已修復 — 速率限制（Rate Limiting）與 Redis 登入失敗鎖定**
   - **位置**：[Program.cs](file:///e:/workstation/ssoproxy/ssoproxy/Program.cs#L98-L163)、[LoginService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/LoginService.cs#L15-L184)、[AuthController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/AuthController.cs#L38-L41)、[HomeController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/HomeController.cs#L59-L74)、[SsoProxyCode.cs](file:///e:/workstation/ssoproxy/ssoproxy/Core/SsoProxyCode.cs#L20-L22)、[appsettings.json](file:///e:/workstation/ssoproxy/ssoproxy/appsettings.json#L20-L33)
   - **修復結果**：
     - 導入 ASP.NET Core `AddRateLimiter` / `UseRateLimiter`：全站入口依用戶端 IP 套用滑動視窗限流（預設 200 次／60 秒，放行 `/health`），並對 `/Login/SubmitSsoLogin`、`/Home/Captcha`、`/api/Auth/token` 套用嚴格 `"login"` 策略（預設 10 次／60 秒），超限回傳 HTTP 429 與 `ResponseEntity`（`SSO-009`）。
     - `LoginService` 透過 Redis 原子遞增（`ssoproxy:auth:fail:{idno}`）與鎖定鍵（`ssoproxy:auth:lockout:{idno}`）實作帳號鎖定（預設連續失敗 5 次鎖定 15 分鐘，回傳 `SSO-008`；登入成功立即清除失敗計數）。

3. **✅ 已修復（正式身分查詢留 `TODO`） — `mode` 環境變數控管模擬身分與管理端／非同步設計缺陷**
   - **位置**：[LoginService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/LoginService.cs#L131-L155)、[ReverseProxyConfigDao.cs](file:///e:/workstation/ssoproxy/ssoproxy/Repository/Proxy/ReverseProxyConfigDao.cs#L279-L407)、[MgrController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/MgrController.cs#L102-L132)、[TokenService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/TokenService.cs#L199-L250)、[HomeController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/HomeController.cs#L186-L209)、[docker-compose.yml](file:///e:/workstation/ssoproxy/docker-compose.yml#L36)、[.env.example](file:///e:/workstation/ssoproxy/.env.example#L1-L2)
   - **修復結果**：
     - 透過 `.env` 注入 `mode` 環境變數：當 `mode=dev` 時維持既有模擬身分（`Y789000130`）；非 `dev` 模式留白（`string.Empty`）並標註 `TODO`，待正式環境對接實際身分來源補齊。
     - `MgrController.Publish` 改呼叫 `ReverseProxyConfigDao.PublishConfigAtomicallyAsync`，以單一資料庫 Transaction 包覆 Cluster／Destination／Route 寫入，中途失敗即自動 Rollback。
     - `TokenService.GetOnlineIdnosAsync` 將預設分頁下推至 Redis `ZCARD`（`SortedSetLengthAsync`）與 `ZREVRANGE`（`SortedSetRangeByRankDescendingAsync`），避免全量載入造成 N+1 與記憶體 DoS；關鍵字查詢亦加上掃描上限。
     - `HomeController.Logout` 改寫為 `async Task<IActionResult>`，移除 `.GetAwaiter().GetResult()` 執行緒阻塞。

---

### A05:2021 – Security Misconfiguration（High）

1. **缺乏基本 HTTP 安全回應標頭與 `AllowedHosts: "*"`**
   - **位置**：[appsettings.json](file:///Users/davidho/workspace/ssoproxy/ssoproxy/appsettings.json#L9)、[Program.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Program.cs)、[f5-ltm.conf](file:///Users/davidho/workspace/ssoproxy/f5-config/f5-ltm.conf)
   - **成因**：允許任意 `Host` 標頭，且未設定 `Content-Security-Policy`、`X-Content-Type-Options: nosniff`、`X-Frame-Options: DENY`（或 CSP `frame-ancestors`）、`Referrer-Policy`、`Strict-Transport-Security`；Kestrel 亦未關閉 `AddServerHeader`。
   - **修復建議**：將 `AllowedHosts` 限制為實際網域清單；在 Middleware 或 Nginx/F5 補齊安全標頭；設定 `options.AddServerHeader = false`。

2. **容器以 `root` 執行與開發模式／內部例外訊息外洩**
   - **位置**：[dockerfile](file:///Users/davidho/workspace/ssoproxy/ssoproxy/dockerfile#L22-L34)、[docker-compose.yml](file:///Users/davidho/workspace/ssoproxy/docker-compose.yml#L33)、[MgrController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/MgrController.cs#L150)、[Error.cshtml](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Views/Shared/Error.cshtml#L16-L25)
   - **成因**：Dockerfile 未建立並切換至非 root 使用者；`MgrController.Publish` 在 500 回應中直接回傳 `ex.Message`；`Error.cshtml` 留有開發模式提示文案。
   - **修復建議**：在 Dockerfile 切換至非特權使用者（例如 `.NET` 內建 `USER $APP_UID`）；正式環境使用 `ASPNETCORE_ENVIRONMENT=Production`；錯誤回應僅回傳通用訊息與 `TraceId`。

---

### A06:2021 – Vulnerable and Outdated Components（Medium-High）

- **位置**：[ssoproxy.csproj](file:///Users/davidho/workspace/ssoproxy/ssoproxy/ssoproxy.csproj#L12-L17)、[bootstrap.min.js](file:///Users/davidho/workspace/ssoproxy/ssoproxy/wwwroot/lib/bootstrap/dist/js/bootstrap.min.js)、[jquery.min.js](file:///Users/davidho/workspace/ssoproxy/ssoproxy/wwwroot/lib/jquery/dist/jquery.min.js)
- **發現**：
  - **Bootstrap `5.1.0`**：受已知 XSS 漏洞影響（**CVE-2024-6484**、**CVE-2024-6531**），需升級至 `5.3.3+`。
  - **jQuery `3.6.0`**：版本較舊，建議升級至 `3.7.1+`（或移除不必要的 jQuery 依賴）。
  - **NuGet 套件過舊**：`Yarp.ReverseProxy 2.1.0`、`StackExchange.Redis 2.7.33`、`NLog.Web.AspNetCore 5.3.0` / `NLog.Extensions.Logging 5.3.0` 均落後最新穩定版（且與同專案的 `ssoproxymgr` NLog 6.3.0 不一致）。
- **修復建議**：升級所有前後端套件至最新安全版本，並在 CI 中加入 `dotnet list package --vulnerable --include-transitive` 自動掃描。

---

### A07:2021 – Identification and Authentication Failures（Critical）

1. **硬編碼弱帳密與明文密碼比對**
   - **位置**：[LoginService.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Services/Auth/LoginService.cs#L29-L46)
   - **成因**：硬編碼帳號密碼（`Y789000130`/`0000`、`admin`/`admin123`），且以一般 `string.Equals` 比對明文密碼，缺乏雜湊與常數時間比對。
   - **修復建議**：移除所有硬編碼帳號，對接正式 IdP／AD／密碼雜湊儲存（Argon2id 或 PBKDF2），並以 `CryptographicOperations.FixedTimeEquals` 進行比對。

2. **管理端 API 暴露所有線上使用者的完整活體 Token**
   - **位置**：[TokenService.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Services/Auth/TokenService.cs#L420-L427)、[MgrController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/MgrController.cs#L158-L175)
   - **成因**：`/api/Mgr/tokens` 回傳每個線上帳號的**完整原始 `Token`**（而不僅是 `MaskedToken` 或內部 Session ID）。一旦管理介面或 IP 白名單遭突破，攻擊者可直接竊取所有線上使用者的有效憑證進行會話劫持。
   - **修復建議**：每筆 Token 在 Redis 改以不可逆雜湊（如 SHA-256 Token ID / `jti`）作為索引與撤銷識別碼，管理查詢 API 僅回傳 `jti` 與 `MaskedToken`，絕不回傳可用於冒充登入的原始 Bearer Token。

3. **✅ 已修復 — API 登出未清除瀏覽器 Cookie 與 Cookie Scope 過寬（2026-12-01 驗證通過）**
   - **位置**：[ISsoCookieService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/ISsoCookieService.cs)、[SsoCookieService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/SsoCookieService.cs)、[AuthController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/AuthController.cs#L84-L148)、[HomeController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/HomeController.cs#L109-L170)、[GlobalDefenseMiddleware.cs](file:///e:/workstation/ssoproxy/ssoproxy/Middleware/GlobalDefenseMiddleware.cs#L29-L90)、[docker-compose.yml](file:///e:/workstation/ssoproxy/docker-compose.yml#L35-L78)、[appsettings.json](file:///e:/workstation/ssoproxy/ssoproxy/appsettings.json#L19)
   - **修復結果**：
     - 抽出 `ISsoCookieService` / `SsoCookieService` 統一處理 Cookie 讀寫與刪除；`POST /api/Auth/logout` 與 `HomeController.Logout` 皆同步呼叫 `DeleteTokenCookie` 清除瀏覽器端 Cookie（含 `__Host-sso_token` 與 `sso_token`）。
     - 移除 `docker-compose.yml` 過寬的 `SsoCookieDomain: .gd.com`，預設採最小權限 **Host-Only（`Domain = null`）**，且在 `Secure = true` 無跨子網域需求時自動升級使用 **`__Host-sso_token`** 前綴 Cookie；跨子網域設定須顯式列於 `Security:AllowedCookieDomains` 白名單方才放行。
     - 經 [SsoCookieAndLogoutTests.cs](file:///e:/workstation/ssoproxy/ssoproxy.Tests/SsoCookieAndLogoutTests.cs) 5 項單元測試驗證通過。

---

### A08:2021 – Software and Data Integrity Failures（High）

1. **外部 CDN 資源缺少 SRI（Subresource Integrity）**
   - **位置**：[SsoLogin.cshtml](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Views/Home/SsoLogin.cshtml#L69)
   - **成因**：直接從 `cdn.jsdelivr.net` 載入 `bootstrap-icons.min.css` 而未加 `integrity` 與 `crossorigin="anonymous"`（甚至應直接本地託管以符合金融內網隔離與供應鏈安全）。
   - **修復建議**：將 `bootstrap-icons` 改為本地靜態資源託管，或補上正確的 `integrity="sha384-..."` 與 `crossorigin="anonymous"`。

2. **Redis 反向代理設定快取缺乏完整性驗證**
   - **位置**：[ReverseProxyConfigService.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Services/Proxy/ReverseProxyConfigService.cs#L135-L150)
   - **成因**：當資料庫暫時不可用時，直接從 Redis 反序列化並套用 YARP 路由與目標位址，未驗證資料簽章（HMAC），也未檢查目標 URL 白名單；若 Redis 遭竄改，所有通過驗證並附帶 `X-User-Info` 的流量可被導向外部伺服器。
   - **修復建議**：對存入 Redis 的組態快照加上 HMAC-SHA256 簽章並在讀取時驗證，同時在 `ApplySnapshot` 套用前驗證所有目標位址白名單。

3. **建置供應鏈鎖定不足**
   - **位置**：[ssoproxy.csproj](file:///Users/davidho/workspace/ssoproxy/ssoproxy/ssoproxy.csproj)、[dockerfile](file:///Users/davidho/workspace/ssoproxy/ssoproxy/dockerfile#L1-L29)
   - **修復建議**：啟用 NuGet Lock File（`RestorePackagesWithLockFile` + `--locked-mode`）並固定 Docker 基礎映像檔 digest。

---

### A09:2021 – Security Logging and Monitoring Failures（Critical）

1. **日誌大量明文外洩登入密碼、完整 Bearer Token 與使用者個資**
   - **位置**：
     - [nlog.config](file:///Users/davidho/workspace/ssoproxy/ssoproxy/nlog.config#L2-L24)（`minlevel="Trace"` 與 `internalLogLevel="Trace"` 全開）
     - [SecurityFilterMiddleware.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Middleware/SecurityFilterMiddleware.cs#L57-L86)（於 `Trace` 等級記錄所有 Header、Cookie 與 **Form 欄位明文值——包含登入密碼 `password`**！）
     - [GlobalDefenseMiddleware.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Middleware/GlobalDefenseMiddleware.cs#L88)（記錄完整 `authHeader`）
     - [LoginService.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Services/Auth/LoginService.cs#L82)、[TokenService.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Services/Auth/TokenService.cs#L49-L80)、[AuthController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/AuthController.cs#L95-L171)、[HomeController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/HomeController.cs#L153)（於 `Info` / `Debug` 等級記錄完整 JWE `Token` 與完整 `userInfo` JSON）
   - **影響**：任何可存取容器 stdout、`/app/logs` 或 ELK 的人員／系統均可直接取得使用者明文密碼與即時有效會話 Token，直接違反專案 `GEMINI.md` 安全原則與 OWASP A09。
   - **修復建議**：
     - 立即移除所有記錄 `password`、`authHeader`、`Token`、`Cookie` 值與敏感 `userInfo` 的日誌語句，僅記錄 `TraceId`、脫敏後的 Token ID（`jti`）與必要操作事件。
     - 將正式環境 `nlog.config` 預設層級調為 `Info`（`internalLogLevel="Warn"`），並加上 `archiveAboveSize` 與 `maxArchiveFiles` 防止磁碟耗盡。
     - 修正 [MgrController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/MgrController.cs#L77) 與 [L141](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/MgrController.cs#L141) 錯誤的 `{}` 佔位符，並補齊管理操作者的身分稽核紀錄。

---

### A10:2021 – Server-Side Request Forgery (SSRF)（High）

1. **YARP 動態目標位址缺乏 URL／主機／網段白名單校驗**
   - **位置**：[MgrController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/MgrController.cs#L112-L132)、[ReverseProxySqlConfigLoader.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Repository/Proxy/ReverseProxySqlConfigLoader.cs#L44-L47)
   - **成因**：`/api/Mgr/publish` 接受任意 `destination.Address` 並寫入資料庫與即時套用至 YARP，未檢核協定（`http`/`https`）、未阻擋 link-local / 雲端 metadata（`169.254.169.254`）或未授權內部節點（如 Redis、MSSQL、內部管理介面）。結合 A01 的 `BypassIpFilter` IP 偽造問題，外部攻擊者可直接將 `ssoproxy` 變成內網 SSRF 跳板。
   - **修復建議**：
     - 在 `MgrController.Publish` 與 `ReverseProxySqlConfigLoader.BuildConfig` 同時強制驗證 `Uri.TryCreate`：僅允許設定檔明確白名單內的協定、主機名稱與連接埠，並封鎖 loopback、link-local 與非目標後端網段。
     - 同步修復 A01 的管理端強驗證與來源 IP 信任鏈。

---

## 建議優先修復順序（Remediation Roadmap）

| 優先級 | 修復項目 | 對應 OWASP |
| :---: | :--- | :--- |
| **P0（立即阻斷）** | 1. 修正 `HttpUtil.GetClientIp` 改用 `UseForwardedHeaders`（設定 `KnownProxies`）與精確 IP/CIDR 比對，並為 `MgrController` 加上強認證<br>2. 清除所有日誌中的明文密碼、Token、Cookie 與 `userInfo`，調整 `nlog.config` 層級<br>3. 在 `GlobalDefenseMiddleware` 入口無條件移除外部傳入的 `X-User-Info`<br>4. ~~移除寫死 JWE 金鑰、明文密碼與版本庫內的 DataProtection XML 金鑰~~ ✅（2026-11-30 已完成程式碼與 Git 退追蹤；仍須完成舊憑證輪替） | A01, A02, A07, A09 |
| **P1（上線前必改）** | 1. ~~改寫為伺服器端一次性 CAPTCHA，並在登入／Token API 導入 Rate Limiting 與帳號鎖定~~ ✅（2026-12-01 已完成修復與驗證）<br>2. `/api/Mgr/tokens` 改以 `jti` 取代回傳原始活體 Token；`/api/Mgr/publish` 加入目標位址白名單防 SSRF<br>3. 修正 `NormalizeReturnUrl`（改用 `Url.IsLocalUrl`）與表單 Anti-CSRF（`[ValidateAntiForgeryToken]`）<br>4. ~~補齊 JWE AAD、Cookie `Secure` 旗標、HSTS~~ ✅（A02 程式層已於 2026-11-30 完成；尚餘 HTTP 安全標頭與正式環境 MSSQL/Redis/F5 TLS 憑證） | A01, A02, A04, A05, A07, A10 |
| **P2（強化與合規）** | 1. 升級 Bootstrap（修補 XSS CVE）、jQuery、YARP、NLog、StackExchange.Redis，移除未加 SRI 的外部 CDN<br>2. Redis 反向代理快取加入 HMAC 完整性驗證、`AllowedHosts` 白名單化、Dockerfile 改用非 root 使用者<br>3. 為所有 Regex 加入 Timeout、將 `SecurityFilterMiddleware` 補齊對 JSON 的合理防禦或調整策略、~~修正 `Logout` sync-over-async~~ ✅（2026-12-01 已改為 `async Task<IActionResult>`） | A03, A05, A06, A08 |
