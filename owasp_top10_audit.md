# `ssoproxy` OWASP Top 10 (2021) 安全檢核報告

> [!CAUTION]
> **整體結論：目前仍無法通過 OWASP Top 10（2021）檢核。**
> `ssoproxy` 作為網路邊界防禦與單一登入閘道，已完成 **A02 程式層**、**A05 安全設定**、**A06 元件升級**，以及 **A01（Open Redirect / Anti-CSRF）** 與 **A04（伺服器端一次性 PNG 驗證碼）** 的修復；但目前仍存在多項 **Critical / High** 風險，包含可被偽造的來源 IP 白名單繞過驗證、管理 API 缺乏強身分驗證、硬編碼弱帳密與管理端暴露未遮罩完整活體 Token、日誌明文記錄登入密碼與完整 Bearer Token、缺乏速率限制與帳號鎖定，以及 YARP 動態目標位址未驗證導致的 SSRF 風險。

---

## 總覽評分表（OWASP Top 10:2021）

| 類別 | 判定 | 風險等級 | 核心問題摘要 |
| :--- | :---: | :---: | :--- |
| **A01:2021** 權限控制失效 (Broken Access Control) | ⚠️ 部分修復 | **Critical（尚餘 IP 信任鏈、X-User-Info 與路徑白名單）** | Open Redirect 與 Anti-CSRF 已修復並通過驗證；尚餘 `X-Forwarded-For` 未驗證即信任、`BypassIP` 子字串比對、`MgrController` 強驗證、繞過路徑未清除 `X-User-Info` 與路徑白名單正規化 |
| **A02:2021** 加密機制失效 (Cryptographic Failures) | ⚠️ 程式層已修復 | **Low（部署層待補 TLS）** | 程式碼與設定檔硬編碼機密、明文 DataProtection XML、JWE GCM AAD／HKDF／`kid`、Cookie `Secure` 與 `ForwardedHeaders`/HSTS 皆已修復並通過驗證；尚餘正式部署層 TLS（MSSQL `TrustServerCertificate=False`、Redis `ssl=true`、F5/Nginx HTTPS 與 DataProtection X.509 憑證） |
| **A03:2021** 注入攻擊 (Injection) | ⚠️ 部分風險 | **Medium** | SQL 參數化查詢本身良好，但 `SecurityFilterMiddleware` 漏檢 JSON Body、黑名單 Regex 無 Timeout 具 ReDoS 風險、未過濾換行字元具 Log Injection 風險 |
| **A04:2021** 不安全設計 (Insecure Design) | ⚠️ 部分修復 | **High（尚餘限流與身分來源）** | 伺服器端一次性 PNG 圖形驗證碼（`RandomNumberGenerator` + Redis `GETDEL` + 雜湊儲存）已修復並通過驗證；尚餘全站 Rate Limiting / 帳號鎖定、`LoginService` 固定模擬使用者資料與管理端／效能設計項目 |
| **A05:2021** 安全設定缺陷 (Security Misconfiguration) | ✅ 已修復 | **Low** | `AllowedHosts` 白名單化、補齊安全標頭（區分本機無 `unsafe-inline` 之嚴格 CSP 與 YARP 代理 `ProxyContentSecurityPolicy`）、顯式 `UseStaticFiles` 優先順序、移除伺服器指紋與 `ex.Message`/`Development` 提示外洩、容器改用 `USER $APP_UID` + 非特權埠 `8080` + Named Volume `ssoproxy-dp-keys`、預設環境收斂為 `Production` |
| **A06:2021** 危險或過舊的元件 (Vulnerable & Outdated Components) | ✅ 已修復 | **Low** | Bootstrap 已升級至 `5.3.9`（修補 CVE-2024-6484 / CVE-2024-6531）、jQuery 升級至 `3.7.1`；NuGet 套件全面升級（`Yarp.ReverseProxy 2.3.0`、`StackExchange.Redis 3.5.0`、`Microsoft.Data.SqlClient 8.0.0`、`NLog.Web.AspNetCore 6.3.0` / `NLog.Extensions.Logging 6.3.0`、`gd` `NLog 6.2.2`），`dotnet list package --vulnerable` 零已知漏洞 |
| **A07:2021** 認證與驗證機制失效 (Identification & Auth Failures) | ⚠️ 部分修復 | **Critical（尚餘硬編碼弱帳密與暴力破解鎖定）** | 管理端 `/api/Mgr/tokens` 已改用不可逆 `TokenId` 並同步更新 `ssoproxymgr`、`POST /api/Auth/logout` 已清除 Cookie 並預設 Host-Only Scope；尚餘硬編碼弱密碼明文比對與暴力破解鎖定 |
| **A08:2021** 軟體與資料完整性失效 (Software & Data Integrity Failures) | ❌ 未通過 | **High** | 外部 CDN CSS 未設 SRI（`integrity`）、Redis 反向代理設定快取缺乏簽章／完整性校驗 |
| **A09:2021** 安全記錄與監控失效 (Security Logging & Monitoring Failures) | ❌ 未通過 | **Critical** | `nlog.config` 預設 `Trace` 等級，加上 Middleware 與 Service 記錄明文表單密碼、完整 `Authorization` 標頭、完整 JWE Token 與使用者個資 |
| **A10:2021** 伺服器端請求偽造 (SSRF) | ❌ 未通過 | **High** | `/api/Mgr/publish` 未驗證 `destination.Address` 的協定、主機與網段，結合 A01 的 IP 繞過風險可將代理指向任意內部服務或中繼資料端點 |

---

## 逐項詳細發現與修復建議

### A01:2021 – Broken Access Control（⚠️ 部分修復｜Open Redirect 與 Anti-CSRF 已修復，尚餘 IP 信任鏈、X-User-Info 與路徑白名單）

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

4. **✅ 已修復 — Open Redirect（開放重導向）**
   - **位置**：[HomeController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/HomeController.cs#L157-L185)、[A01OpenRedirectAndCsrfTests.cs](file:///e:/workstation/ssoproxy/ssoproxy.Tests/A01OpenRedirectAndCsrfTests.cs)
   - **修復結果**：`NormalizeReturnUrl` 已改為嚴格檢核本機相對路徑（拒絕控制字元、反斜線 `\`、`//`、`/\` 及非 `/` 開頭字串，並整合 `Url.IsLocalUrl`），不符時一律退回 `"/"`；`SubmitSsoLogin` 亦統一傳遞正規化後的 `safeReturnUrl`。

5. **✅ 已修復 — 登入／登出表單與 Cookie API 缺少 Anti-CSRF 防護**
   - **位置**：[Program.cs](file:///e:/workstation/ssoproxy/ssoproxy/Program.cs#L48-L65)、[HomeController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/HomeController.cs#L93-L238)、[SsoLogin.cshtml](file:///e:/workstation/ssoproxy/ssoproxy/Views/Home/SsoLogin.cshtml#L22-L23)、[CookieCsrfValidator.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/CookieCsrfValidator.cs)、[AuthController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/AuthController.cs#L90-L120)、[A01OpenRedirectAndCsrfTests.cs](file:///e:/workstation/ssoproxy/ssoproxy.Tests/A01OpenRedirectAndCsrfTests.cs)
   - **修復結果**：
     - [Program.cs](file:///e:/workstation/ssoproxy/ssoproxy/Program.cs#L48-L65) 已顯式配置 Antiforgery Cookie（`sso_antiforgery`、`HttpOnly`、`SameSite=Lax`、正式環境強制 `Secure`）；[SsoLogin.cshtml](file:///e:/workstation/ssoproxy/ssoproxy/Views/Home/SsoLogin.cshtml#L22-L23) 加上 `@Html.AntiForgeryToken()`，且 [HomeController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/HomeController.cs#L94) `SubmitSsoLogin` 與 `Logout` 皆加上 `[ValidateAntiForgeryToken]`。
     - [AuthController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/AuthController.cs#L90-L120) `POST /api/Auth/logout` 於以 `sso_token` Cookie 驗證時，透過 [CookieCsrfValidator.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/CookieCsrfValidator.cs) 嚴格驗證 `Sec-Fetch-Site` 與同源 `Origin` / `Referer`（不符回傳 403 且不撤銷 Token），同時維持 `Authorization: Bearer` 原生 App 呼叫相容。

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

### A04:2021 – Insecure Design（⚠️ 部分修復｜伺服器端 CAPTCHA 已修復，尚餘限流與身分來源）

1. **✅ 已修復 — 伺服器端一次性 PNG 圖形驗證碼（零依賴純 C# PNG + Redis `GETDEL` + 雜湊儲存）**
   - **位置**：[CaptchaService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/CaptchaService.cs)、[CaptchaPngRenderer.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/CaptchaPngRenderer.cs)、[HomeController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/HomeController.cs#L46-L115)、[SsoLogin.cshtml](file:///e:/workstation/ssoproxy/ssoproxy/Views/Home/SsoLogin.cshtml)、[PathValidatorService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/PathValidatorService.cs#L10-L18)、[CaptchaServiceTests.cs](file:///e:/workstation/ssoproxy/ssoproxy.Tests/CaptchaServiceTests.cs)
   - **修復結果**：
     - 已完全移除前端 JS 產生驗證碼與隱藏欄位 `captchaValue`；改由後端 `CaptchaService` 以 `RandomNumberGenerator` 產生驗證碼與 32 碼十六進位 `captchaId`，並以零外部相依純 C# `CaptchaPngRenderer` 繪製含干擾線、旋轉字元、正弦波扭曲與噪點的 24-bit RGB PNG。
     - Redis 僅儲存 `{captchaId}:{code}` 的 SHA-256 雜湊摘要（TTL 180 秒），不存明文答案；驗證時透過 `IRedisDatabase.GetDeleteStringAsync`（`GETDEL`）原子讀取並立即刪除，以 `CryptographicOperations.FixedTimeEquals` 常數時間比對，確保單次消耗、不可重放，Redis 異常時採 fail-closed 策略。
     - 新增免登入刷圖端點 `GET /Home/Captcha`（`no-store`）並更新 `SsoLogin.cshtml` 僅傳送不透明 `captchaId`；`/api/Auth/token` 為原生 App API 端點，維持無圖形驗證碼設計（仍待第 2 項速率限制與帳號鎖定補強）。

2. **缺乏速率限制（Rate Limiting）與登入失敗鎖定**
   - **位置**：[Program.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Program.cs)、[LoginService.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Services/Auth/LoginService.cs)、[AuthController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/AuthController.cs)
   - **成因**：未設定 ASP.NET Core `AddRateLimiter` / `UseRateLimiter`，亦無登入失敗次數累計與帳號暫時鎖定。
   - **修復建議**：針對 `/Login/SubmitSsoLogin`、`/api/Auth/token` 及整體代理入口套用滑動視窗／Token Bucket 速率限制（基於真實用戶端 IP 與帳號），並於 Redis 實作登入失敗退避／鎖定策略。

3. **硬編碼模擬使用者身分資訊與管理端操作設計缺陷**
   - **位置**：[LoginService.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Services/Auth/LoginService.cs#L58-L70)、[MgrController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/MgrController.cs#L102-L132)、[TokenService.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Services/Auth/TokenService.cs#L200-L215)、[HomeController.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Controllers/HomeController.cs#L155)
   - **成因**：
     - 無論哪個帳號登入，皆注入同一組硬編碼 `ID = "Y789000130"` 帳號資料至 `X-User-Info`。
     - `MgrController.Publish` 寫入多個資料表未使用資料庫 Transaction，中途失敗將導致路由組態殘缺。
     - `GetOnlineIdnosAsync` 先全量載入所有線上帳號並對每張 Token 逐筆查 Redis（N+1）再做記憶體分頁，高並發下容易引發效能退化或 DoS。
     - `HomeController.Logout` 為 `void` 且呼叫 `.GetAwaiter().GetResult()`，存在執行緒池阻塞風險。
   - **修復建議**：改為查詢實際身分來源並與登入帳號綁定；`Publish` 改以單一 Transaction 執行；將 `Logout` 改為 `async Task<IActionResult>`；將分頁下推至 Redis `ZREVRANGE` 區間查詢。

---

### A05:2021 – Security Misconfiguration（✅ 已修復｜2026-12-06 重驗）

> [!NOTE]
> **2026-12-06 修復與驗證摘要**：`ssoproxy` A05 全部 5 個面向均已修復並經重驗通過（[A05SecurityMisconfigurationTests.cs](file:///e:/workstation/ssoproxy/ssoproxy.Tests/A05SecurityMisconfigurationTests.cs) **11/11 通過**、全套 `dotnet test` **99/99 通過**）；包含區分本機嚴格 CSP 與 YARP 代理策略、顯式 `UseStaticFiles` 優先順序與 Named Volume 金鑰隔離。

1. **✅ 已修復 — HTTP 安全回應標頭、`AllowedHosts` 白名單化與隱藏伺服器指紋**
   - **位置**：[appsettings.json](file:///e:/workstation/ssoproxy/ssoproxy/appsettings.json#L9-L33)、[SecurityHeadersMiddleware.cs](file:///e:/workstation/ssoproxy/ssoproxy/Middleware/SecurityHeadersMiddleware.cs)、[Program.cs](file:///e:/workstation/ssoproxy/ssoproxy/Program.cs#L36-L224)、[SsoLogin.cshtml](file:///e:/workstation/ssoproxy/ssoproxy/Views/Home/SsoLogin.cshtml#L69-L73)、[sso-login.js](file:///e:/workstation/ssoproxy/ssoproxy/wwwroot/js/sso-login.js)、[f5-ltm.conf](file:///e:/workstation/ssoproxy/f5-config/f5-ltm.conf#L13-L23)、[A05SecurityMisconfigurationTests.cs](file:///e:/workstation/ssoproxy/ssoproxy.Tests/A05SecurityMisconfigurationTests.cs)
   - **修復結果**：
     - `AllowedHosts` 已由 `"*"` 收斂為明確網域／節點白名單。
     - 關閉 Kestrel `AddServerHeader` 與 Nginx `server_tokens off;`，並透過 `SecurityHeadersMiddleware` 統一移除 `Server` / `X-Powered-By` 與補齊 `X-Content-Type-Options: nosniff`、`X-Frame-Options: DENY`、`Referrer-Policy`、`Permissions-Policy`。
     - 已將 `SsoLogin.cshtml` 內嵌腳本抽離至 `wwwroot/js/sso-login.js`，使 `ssoproxy` 本機頁面套用無 `'unsafe-inline'` 之 `script-src 'self'`；針對 YARP 代理後端請求改套用 `ProxyContentSecurityPolicy`（`frame-ancestors 'none'`）且不覆寫下游既有 CSP，同時於 `Program.cs` 顯式將 `app.UseRouting()` 置於 `app.UseStaticFiles()` 之後，確保本機靜態資源不會被 YARP `catch-all` 路由攔截。

2. **✅ 已修復 — 容器非 `root` 執行、`Production` 預設環境與錯誤訊息去敏化**
   - **位置**：[ssoproxy/dockerfile](file:///e:/workstation/ssoproxy/ssoproxy/dockerfile)、[ssoproxymgr/dockerfile](file:///e:/workstation/ssoproxy/ssoproxymgr/dockerfile)、[docker-compose.yml](file:///e:/workstation/ssoproxy/docker-compose.yml)、[.env.example](file:///e:/workstation/ssoproxy/.env.example)、[PathValidatorService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/PathValidatorService.cs#L10-L19)、[GlobalDefenseMiddleware.cs](file:///e:/workstation/ssoproxy/ssoproxy/Middleware/GlobalDefenseMiddleware.cs#L134-L151)、[MgrController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/MgrController.cs#L145-L155)、[Error.cshtml](file:///e:/workstation/ssoproxy/ssoproxy/Views/Shared/Error.cshtml)
   - **修復結果**：
     - `ssoproxy` 與 `ssoproxymgr` Dockerfile 皆已改用非特權使用者 `USER $APP_UID` 與非特權埠 `8080`，並授權 `/app/logs` 與 `/app/dp-keys` 目錄；`docker-compose.yml` 改採 Named Volume `ssoproxy-dp-keys:/app/dp-keys` 解決 Windows bind mount 下非 `root` 容器無法存取金鑰問題，並於 `PathValidatorService` 放行 `/Home/Error` 及在 `GlobalDefenseMiddleware` 防止錯誤頁重導向死迴圈。
     - `docker-compose.yml` 已改為 `${ASPNETCORE_ENVIRONMENT:-Production}`，並將 `Security:EnableHttpsEnforcement` 改為 nullable 環境自適應覆寫（本地 HTTP PoC 預設為 `false`，正式 HTTPS 環境須於 `.env` 將 `REQUIRE_SECURE_COOKIE` 與 `ENABLE_HTTPS_ENFORCEMENT` 設為 `true`）。
     - `MgrController.Publish` 發生例外時改以日誌記錄完整堆疊並回傳通用訊息與 `TraceId`；`Error.cshtml` 已移除 `Development Mode` 與 `ASPNETCORE_ENVIRONMENT` 提示文案。
   - **延伸提醒**：姊妹管理服務 [ssoproxymgr](file:///e:/workstation/ssoproxy/ssoproxymgr/Program.cs) 已套用非 `root` 容器與 `Production` 預設環境，後續可視需求對齊 `AddServerHeader = false`、安全標頭與 `AllowedHosts`。

---

### A06:2021 – Vulnerable and Outdated Components（✅ 已修復｜2026-12-07 重驗）

> [!NOTE]
> **2026-12-07 修復與驗證摘要**：所有過舊與含已知 CVE 之前後端元件均已升級至最新穩定版本，並經 `dotnet list package --vulnerable --include-transitive`（0 漏洞）、`dotnet list package --outdated`（`ssoproxy` / `gd` / `ssoproxymgr` 均無過舊套件）與 [A06OutdatedComponentsTests.cs](file:///e:/workstation/ssoproxy/ssoproxy.Tests/A06OutdatedComponentsTests.cs) 驗證通過。

- **位置**：[ssoproxy.csproj](file:///e:/workstation/ssoproxy/ssoproxy/ssoproxy.csproj#L11-L18)、[gd.csproj](file:///e:/workstation/ssoproxy/gd/gd.csproj#L14-L16)、[ssoproxymgr.csproj](file:///e:/workstation/ssoproxy/ssoproxymgr/ssoproxymgr.csproj#L18-L21)、[ssoproxy.Tests.csproj](file:///e:/workstation/ssoproxy/ssoproxy.Tests/ssoproxy.Tests.csproj#L9-L16)、[bootstrap.min.css](file:///e:/workstation/ssoproxy/ssoproxy/wwwroot/lib/bootstrap/dist/css/bootstrap.min.css)、[bootstrap.bundle.min.js](file:///e:/workstation/ssoproxy/ssoproxy/wwwroot/lib/bootstrap/dist/js/bootstrap.bundle.min.js)、[jquery.min.js](file:///e:/workstation/ssoproxy/ssoproxy/wwwroot/lib/jquery/dist/jquery.min.js)、[A06OutdatedComponentsTests.cs](file:///e:/workstation/ssoproxy/ssoproxy.Tests/A06OutdatedComponentsTests.cs)
- **修復結果**：
  - **Bootstrap `5.1.0` → `5.3.9`**：已清除舊版殘留檔並更換為官方 `5.3.9`（修補 **CVE-2024-6484**、**CVE-2024-6531**）。
  - **jQuery `3.6.0` → `3.7.1`**：已清除舊版 `3.6.0` 檔案並升級至 `3.7.1`。
  - **NuGet 套件全面升級並統一版本**：
    - `ssoproxy`：`Yarp.ReverseProxy 2.3.0`、`StackExchange.Redis 3.5.0`、`Microsoft.Data.SqlClient 8.0.0`、`NLog.Web.AspNetCore 6.3.0`、`NLog.Extensions.Logging 6.3.0`。
    - `gd`：`NLog 6.2.2`。
    - `ssoproxymgr`：`Microsoft.Data.SqlClient 8.0.0`、`NLog.Web.AspNetCore 6.3.0`。
    - `ssoproxy.Tests`：`Microsoft.NET.Test.Sdk 18.12.0`、`xunit 2.9.3`、`xunit.runner.visualstudio 3.1.0`。

---

### A07:2021 – Identification and Authentication Failures（⚠️ 部分修復｜已修復活體 Token 暴露與 Cookie 登出／Scope，尚餘弱帳密與鎖定）

1. **硬編碼弱帳密與明文密碼比對**
   - **位置**：[LoginService.cs](file:///Users/davidho/workspace/ssoproxy/ssoproxy/Services/Auth/LoginService.cs#L29-L46)
   - **成因**：硬編碼帳號密碼（`Y789000130`/`0000`、`admin`/`admin123`），且以一般 `string.Equals` 比對明文密碼，缺乏雜湊與常數時間比對。
   - **修復建議**：移除所有硬編碼帳號，對接正式 IdP／AD／密碼雜湊儲存（Argon2id 或 PBKDF2），並以 `CryptographicOperations.FixedTimeEquals` 進行比對。

2. **✅ 已修復 — 管理端 API 暴露所有線上使用者的完整活體 Token**
   - **位置**：[TokenService.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/TokenService.cs)、[TokenManagementModels.cs](file:///e:/workstation/ssoproxy/ssoproxy/Models/TokenManagementModels.cs#L31-L54)、[MgrController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/MgrController.cs#L240-L265)、[TokenManagerService.cs](file:///e:/workstation/ssoproxy/ssoproxymgr/Services/TokenManagerService.cs#L162-L185)、[TokenApiController.cs](file:///e:/workstation/ssoproxy/ssoproxymgr/Controllers/TokenApiController.cs#L96-L120)、[Index.cshtml](file:///e:/workstation/ssoproxy/ssoproxymgr/Views/Token/Index.cshtml#L317-L345)、[A07AuthenticationHardeningTests.cs](file:///e:/workstation/ssoproxy/ssoproxy.Tests/A07AuthenticationHardeningTests.cs)
   - **修復結果**：
     - Redis 主鍵與 `idno` 索引已全面改以不可逆 SHA-256 `TokenId`（`ssoproxy:token:{tokenId}` 與 `ssoproxy:token:meta:{tokenId}`）儲存；`GenerateJweToken` 亦加入唯一 `jti`。
     - `ActiveTokenDetail` 已移除 `Token` 屬性，`/api/Mgr/tokens` 僅回傳 `tokenId` 與 `maskedToken`；`ssoproxymgr` 已同步改以 `tokenId` 進行單筆撤銷（後端亦向下相容原始 Token 撤銷）。

3. **✅ 已修復 — API 登出未清除瀏覽器 Cookie 與 Cookie Scope 過寬**
   - **位置**：[SsoCookieHelper.cs](file:///e:/workstation/ssoproxy/ssoproxy/Services/Auth/SsoCookieHelper.cs)、[AuthController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/AuthController.cs#L85-L165)、[HomeController.cs](file:///e:/workstation/ssoproxy/ssoproxy/Controllers/HomeController.cs#L139-L215)、[GlobalDefenseMiddleware.cs](file:///e:/workstation/ssoproxy/ssoproxy/Middleware/GlobalDefenseMiddleware.cs#L80-L85)、[docker-compose.yml](file:///e:/workstation/ssoproxy/docker-compose.yml#L38-L42)、[appsettings.json](file:///e:/workstation/ssoproxy/ssoproxy/appsettings.json#L9-L28)、[A07AuthenticationHardeningTests.cs](file:///e:/workstation/ssoproxy/ssoproxy.Tests/A07AuthenticationHardeningTests.cs)
   - **修復結果**：
     - 已抽離 `SsoCookieHelper`，讓 `POST /api/Auth/logout` 移除 Redis 後同步清除瀏覽器認證 Cookie。
     - `SsoCookieDomain` 預設改為空值（Host-Only Cookie），拒絕過寬頂級網域（如 `.com`），並支援透過 `Security:UseHostPrefixCookie` 啟用 `__Host-sso_token` 前綴。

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
| **P1（上線前必改）** | 1. ~~改寫為伺服器端一次性 CAPTCHA~~ ✅（2026-12-05 已完成）；仍須在登入／Token API 導入 Rate Limiting 與帳號鎖定<br>2. ~~`/api/Mgr/tokens` 改以不可逆 `TokenId` 取代回傳原始活體 Token~~ ✅（2026-12-07 已完成）；仍須於 `/api/Mgr/publish` 加入目標位址白名單防 SSRF<br>3. ~~修正 `NormalizeReturnUrl`（改用 `Url.IsLocalUrl`）與表單／Cookie API Anti-CSRF（`[ValidateAntiForgeryToken]`）~~ ✅（2026-12-05 已完成）<br>4. ~~補齊 JWE AAD、Cookie `Secure` 旗標、HSTS 與 HTTP 安全標頭~~ ✅（A02 程式層與 A05 已於 2026-12-06 完成；尚餘正式環境 MSSQL/Redis/F5 TLS 憑證與啟用 HTTPS 旗標） | A01, A02, A04, A05, A07, A10 |
| **P2（強化與合規）** | 1. ~~升級 Bootstrap（修補 XSS CVE）、jQuery、YARP、NLog、StackExchange.Redis~~ ✅（2026-12-07 已完成）；仍須移除未加 SRI 的外部 CDN（A08）<br>2. ~~`AllowedHosts` 白名單化、Dockerfile 改用非 root 使用者~~ ✅（2026-12-06 已完成）；仍須為 Redis 反向代理快取加入 HMAC 完整性驗證<br>3. 為所有 Regex 加入 Timeout、將 `SecurityFilterMiddleware` 補齊對 JSON 的合理防禦或調整策略、修正 `Logout` sync-over-async | A03, A05, A06, A08 |
