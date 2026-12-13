# 獨立圖形驗證碼服務 測試計畫與測試案例文件 (Test Plan & Test Cases)

> **Feature Slug：** `captcha-service`  
> **版本 / 日期：** `v1.0` / `2026-12-12`  
> **狀態：** `已完成 (Verified)`  
> **對應文件：**
> - 需求：[../requirements/captcha-service.md](../requirements/captcha-service.md)
> - SA：[../sa/captcha-service-sa.md](../sa/captcha-service-sa.md)
> - SD：[../sd/captcha-service-sd.md](../sd/captcha-service-sd.md)

---

## 1. 測試範圍與策略 (Test Scope & Strategy)

* **測試層級**：
  * [x] 單元測試（後端 `captchaservice.Tests` 與 `ssoproxy.Tests`：.NET 10 xUnit）
  * [x] API / Filter / Middleware 測試（驗證 `ResponseEntity` 格式、`ApiKeyAuthFilter`、`GlobalExceptionMiddleware`、CORS 與 `Cache-Control`）
  * [x] 安全與邊界測試（一次性消耗、跨 `AppId`/跨 `Scene` 隔離、常數時間比對、偽造 `X-Forwarded-For`、限流 429、Fail-Closed）
  * [ ] 整合 / E2E 驗證（Docker Compose + Nginx LB + `ssoproxy` + `captchaservice` + Redis Sentinel）
* **Mock / Stub 策略**：
  * `captchaservice.Tests` 嚴禁依賴真實 Redis 連線，一律以 Moq 模擬 `IChallengeRepository`、`IRateLimitRepository`，並使用記憶體字典模擬 `GETDEL` 一次性語意。
  * `ssoproxy.Tests` 以 Moq 模擬 `ICaptchaServiceProxy` 與自訂 `HttpMessageHandler` 測試逾時、503、非預期 JSON 與 Fail-Closed 流程。
  * 所有測試 Fixtures 使用合成假金鑰（例如 `test-api-key-ssoproxy-0000000000000000`），嚴禁硬編碼真實密鑰。

---

## 2. 單元測試案例清單 (Unit Test Cases)

### 2.1 `captchaservice.Tests`（獨立驗證碼服務核心）

| 案例編號 | 對應需求 / 規則 | 測試類別與方法 (SUT) | 情境類型 | 前置條件與輸入 (Arrange / Act) | 預期結果 (Assert) | 對應測試檔案 | 狀態 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `TC-01` | `REQ-01` / `AC-01` / `BR-01` / `BR-02` | `ChallengeService.GenerateAsync` | 正常路徑 | 傳入已註冊且啟用之 `appId="ssoproxy"`、`scene="login"`；Mock 限流放行與 Redis 寫入成功 | 回傳 32 字元小寫 Hex `captchaId`、有效 Base64 PNG `imageDataUrl`、`expiresInSeconds=180`、`challengeType="Alphanumeric"`，並以正確 Key `captcha:challenge:ssoproxy:login:{id}` 與雜湊寫入 Redis | `captchaservice.Tests/ChallengeServiceTests.cs` | ✅ |
| `TC-02` | `REQ-01` / `BR-02` | `ChallengeService.GenerateAsync` | 邊界條件 | `appId="ssoproxy"`、`scene=null`（省略情境） | 自動套用 `DefaultScene="login"` 並正常產生挑戰 | `captchaservice.Tests/ChallengeServiceTests.cs` | ✅ |
| `TC-03` | `REQ-01` / `AC-02` / `BR-01` / `ERR-01` | `ChallengeService.GenerateAsync` | 異常 / 錯誤碼 | 傳入未註冊 `appId="unknown"` 或已停用（`Enabled=false`）之 `appId` | 拋出 `GDException(CaptchaExCode.InvalidAppId)`（`CAP-001`），不呼叫繪圖與 Redis 寫入 | `captchaservice.Tests/ChallengeServiceTests.cs` | ✅ |
| `TC-04` | `REQ-01` / `AC-02` / `BR-02` / `ERR-02` | `ChallengeService.GenerateAsync` | 異常 / 錯誤碼 | 傳入有效 `appId="ssoproxy"` 但未授權之 `scene="admin-reset"` | 拋出 `GDException(CaptchaExCode.InvalidScene)`（`CAP-002`），不呼叫繪圖與 Redis 寫入 | `captchaservice.Tests/ChallengeServiceTests.cs` | ✅ |
| `TC-05` | `REQ-02` / `AC-03` / `BR-03` | `ChallengeContentGenerator.Generate` | 正常路徑 | 指定 `Alphanumeric` 題型，連續產生 200 次（測試長度 4 與超界值 2、12） | 長度正確鉗制於 `[4, 8]`；所有字元皆屬於排除 `0/O/1/I/l` 之安全字元集 | `captchaservice.Tests/ChallengeContentGeneratorTests.cs` | ✅ |
| `TC-06` | `REQ-02` / `AC-04` / `BR-04` | `ChallengeContentGenerator.Generate` | 正常路徑 | 指定 `Math` 題型，連續產生 200 次 | 產生合法加減算式（如 `A + B = ?` 或 `A - B = ?`），答案為非負整數字串且與算式運算結果完全一致 | `captchaservice.Tests/ChallengeContentGeneratorTests.cs` | ✅ |
| `TC-07` | `REQ-02` / `AC-03` / `AC-04` | `CaptchaImageRenderer.Render` | 正常路徑 | 分別渲染英數文字 `"7K9P"` 與算術式 `"12 - 5 = ?"` | 輸出非空位元組陣列、以合法 PNG 簽章 `89 50 4E 47 0D 0A 1A 0A` 開頭、IHDR 尺寸正確且含完整 IEND 區塊 | `captchaservice.Tests/CaptchaImageRendererTests.cs` | ✅ |
| `TC-08` | `REQ-03` / `AC-05` / `BR-06` / `BR-07` | `ChallengeService.VerifyAsync` | 正常路徑 | 產生挑戰後，以相同 `appId`、`scene`、`captchaId` 與小寫前後含空白之正確答案（如 `" 7k9p "`）呼叫驗證，隨後再重送一次相同請求 | 首次回傳 `verified=true`；第二次因原子 `GETDEL` 已刪除回傳 `verified=false` | `captchaservice.Tests/ChallengeServiceTests.cs` | ✅ |
| `TC-09` | `REQ-03` / `AC-06` / `BR-07` | `ChallengeService.VerifyAsync` | 安全測試 | 產生挑戰後，先送錯誤答案驗證，再送正確答案驗證 | 首次回傳 `verified=false` 且挑戰已被 `GETDEL` 消耗；第二次即便送正確答案仍回傳 `verified=false` | `captchaservice.Tests/ChallengeServiceTests.cs` | ✅ |
| `TC-10` | `REQ-03` / `AC-07` / `BR-06` | `ChallengeService.VerifyAsync` | 安全測試 | 為 `(ssoproxy, login)` 產生挑戰，改以 `(ssoproxy, register)` 或 `(otherapp, login)` 嘗試驗證相同 `captchaId` 與正確答案 | 回傳 `verified=false`（Key 命名空間與雜湊綁定隔離），原挑戰不受跨情境請求消耗 | `captchaservice.Tests/ChallengeServiceTests.cs` | ✅ |
| `TC-11` | `REQ-03` / `BR-05` | `ChallengeService.VerifyAsync` | 邊界條件 | 傳入空值、長度不足或非 Hex 字元之 `captchaId`（如 `"../etc"`、`"xyz"`） | 直接回傳 `verified=false`，**不呼叫** Redis `GETDEL` | `captchaservice.Tests/ChallengeServiceTests.cs` | ✅ |
| `TC-12` | `REQ-02` / `AC-04` / `BR-04` | `ChallengeService.VerifyAsync` | 正常 / 邊界 | `Math` 題型分別輸入正確整數字串（含前後空白）、錯誤數字、非數字字串 | 正確整數回傳 `verified=true`；錯誤數字與非數字皆回傳 `verified=false` 且立即消耗 | `captchaservice.Tests/ChallengeServiceTests.cs` | ✅ |
| `TC-13` | `REQ-03` / `AC-08` / `BR-08` / `BR-09` / `ERR-05` | `ApiKeyAuthFilter.OnActionExecutionAsync` | 安全 / 錯誤碼 | 內部 `/verify` 請求缺少 `X-Api-Key` 或帶入錯誤金鑰 | 拋出 `GDException(CaptchaExCode.MissingOrInvalidApiKey)`（`CAP-005` / HTTP 401） | `captchaservice.Tests/ApiKeyAuthFilterTests.cs` | ✅ |
| `TC-14` | `REQ-03` / `AC-07` / `BR-09` / `ERR-06` | `ChallengeService.VerifyAsync` | 安全 / 錯誤碼 | `X-Api-Key` 驗證為 `appA`，但 Request Body 傳入 `appId="appB"` | 拋出 `GDException(CaptchaExCode.AppIdMismatch)`（`CAP-006` / HTTP 403），不存取 Redis | `captchaservice.Tests/ChallengeServiceTests.cs` | ✅ |
| `TC-15` | `REQ-04` / `AC-09` / `BR-10` / `ERR-03` | `RateLimitService.EnsureWithinLimitAsync` | 安全 / 錯誤碼 | Mock IP 計數或 `AppId` 計數超過設定上限（`current > limit`） | 拋出 `GDException(CaptchaExCode.RateLimitExceeded)`（`CAP-003` / HTTP 429）並附帶 `RetryAfterSeconds >= 1` | `captchaservice.Tests/RateLimitServiceTests.cs` | ✅ |
| `TC-16` | `REQ-04` / `BR-10` | `ChallengeController.Generate` | 安全測試 | 非受信任來源 IP 偽造 `X-Forwarded-For: 1.2.3.4` 呼叫公開端點 | 忽略偽造標頭，以實際連線 `RemoteIpAddress` 執行限流計數 | `captchaservice.Tests/ChallengeControllerTests.cs` | ✅ |
| `TC-17` | `REQ-01` / `REQ-03` / `BR-12` / `ERR-08` | `ChallengeService.GenerateAsync` / `VerifyAsync` | 異常 / 錯誤碼 | Mock Redis Repository 拋出連線例外 | 轉拋 `GDException(CaptchaExCode.RedisUnavailable)`（`CAP-008` / HTTP 503），不回傳無效挑戰亦不放行驗證 | `captchaservice.Tests/ChallengeServiceTests.cs` | ✅ |
| `TC-18` | `REQ-01` / `AC-01` / `ERR-10` | `GlobalExceptionMiddleware.InvokeAsync` | 異常封裝 | 下游拋出 `GDException(CAP-003)` 或未預期 `InvalidOperationException` | 分別轉換為 HTTP `429`（含 `Retry-After`）與 `500`（`99-999`）之標準 `ResponseEntity` JSON，不洩漏 StackTrace | `captchaservice.Tests/GlobalExceptionMiddlewareTests.cs` | ✅ |
| `TC-19` | `REQ-04` / `AC-10` / `BR-11` | `AppRegistryService.GetAllowedOrigins` | 正常 / 安全 | 組態設定多個啟用與停用 App 的 `AllowedOrigins` | 僅彙整啟用 App 之合法 Origin（去重且忽略空白），停用 App 的 Origin 不被納入 CORS 白名單 | `captchaservice.Tests/AppRegistryServiceTests.cs` | ✅ |

### 2.2 `ssoproxy.Tests`（`ssoproxy` 整合遷移）

| 案例編號 | 對應需求 / 規則 | 測試類別與方法 (SUT) | 情境類型 | 前置條件與輸入 (Arrange / Act) | 預期結果 (Assert) | 對應測試檔案 | 狀態 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `TC-20` | `REQ-05` / `AC-11` | `CaptchaServiceProxy.VerifyAsync` | 正常路徑 | Mock `HttpMessageHandler` 回傳 `200 OK` + `{ header: { code: "00-000" }, body: { verified: true } }` | 請求攜帶正確 `X-Api-Key` 與 `RequestEntity`（`appId`, `scene`, `captchaId`, `userInput`），回傳 `true` | `ssoproxy.Tests/CaptchaServiceProxyTests.cs` | ✅ |
| `TC-21` | `REQ-05` / `AC-05` | `CaptchaServiceProxy.VerifyAsync` | 正常失敗路徑 | Mock `HttpMessageHandler` 回傳 `200 OK` + `{ header: { code: "CAP-004" }, body: { verified: false } }` | 回傳 `false`（不拋出系統異常） | `ssoproxy.Tests/CaptchaServiceProxyTests.cs` | ✅ |
| `TC-22` | `REQ-05` / `AC-12` / `BR-12` | `CaptchaServiceProxy.VerifyAsync` | 異常 / Fail-Closed | Mock `HttpMessageHandler` 回傳 `503`、`401`、`TaskCanceledException`（逾時）或損毀 JSON | 拋出 `GDException(SsoProxyCode.CaptchaServiceUnavailable)`（`SSO-008`），且不自動重試 | `ssoproxy.Tests/CaptchaServiceProxyTests.cs` | ✅ |
| `TC-23` | `REQ-05` / `AC-11` | `HomeController.SsoLogin` | 正常路徑 | GET `/Home/SsoLogin?returnUrl=/app` | 不呼叫後端產生驗證碼，正確設定 `ViewData["CaptchaEndpoint"]`、`ViewData["CaptchaAppId"]`、`ViewData["CaptchaScene"]` 與安全化 `ReturnUrl` | `ssoproxy.Tests/HomeControllerSsoLoginTests.cs` | ✅ |
| `TC-24` | `REQ-05` / `AC-12` / `BR-12` | `HomeController.SubmitSsoLogin` | 異常 / Fail-Closed | Mock `ICaptchaService.ValidateAsync` 拋出 `GDException(SsoProxyCode.CaptchaServiceUnavailable)` | 導回 `SsoLogin`、`TempData["ErrorMessage"]` 顯示不可用提示、**不呼叫** `ILoginService.AuthenticateAsync` 且不設定 Auth Cookie | `ssoproxy.Tests/HomeControllerSsoLoginTests.cs` | ✅ |

---

## 3. 整合與端對端驗證案例 (Integration / E2E Cases)

| 案例編號 | 對應 AC | 操作步驟 | 預期結果（含 HTTP 狀態、Header、日誌） | 驗證狀態 |
| :--- | :--- | :--- | :--- | :--- |
| `E2E-01` | `AC-01`, `AC-11` | 啟動 `docker-compose up --build -d`，以瀏覽器開啟 `http://test1.gd.com/Home/SsoLogin`，點擊驗證碼圖片重整，輸入正確帳密與驗證碼送出 | 前端 `POST /captcha/api/v1/challenges` 回傳 `200` + `Cache-Control: no-store`；提交後 `ssoproxy` 內部驗證通過，成功核發 SSO Cookie 並導向目標頁 | ⬜ |
| `E2E-02` | `AC-05`, `AC-06` | 以 `curl` 透過公開端點取得 `captchaId`，使用錯誤答案呼叫登入後再以同一 `captchaId` 送出正確答案 | 第一次與第二次登入皆被導回 `SsoLogin` 並顯示驗證碼錯誤；`captchaservice` 日誌記錄 `[CAPTCHA_VERIFY_FAIL]` 且無明文答案 | ⬜ |
| `E2E-03` | `AC-08` | 自宿主機透過 Nginx 呼叫 `POST http://test1.gd.com/captcha/internal/v1/challenges/verify` | Nginx 直接回傳 `403 Forbidden`，請求不觸達 `captchaservice` | ⬜ |
| `E2E-04` | `AC-09` | 短時間內連續發送超過限流上限之 `POST http://test1.gd.com/captcha/api/v1/challenges` | 觸發 Nginx 或應用層限流，回傳 `429 Too Many Requests`（應用層含 `Retry-After` 與 `CAP-003`） | ⬜ |
| `E2E-05` | `AC-10` | 攜帶白名單內 Origin（`http://test1.gd.com`）與白名單外 Origin（`http://evil.example`）發送預檢 `OPTIONS` 與 `POST` 請求 | 僅合法 Origin 收到對應 `Access-Control-Allow-Origin` 標頭，非法 Origin 不回傳允許標頭 | ⬜ |
| `E2E-06` | `AC-12` | 執行 `docker-compose stop sso-poc-captcha`，接著於 `SsoLogin` 嘗試載入驗證碼並強制送出表單 | 前端顯示驗證碼載入失敗提示；送出登入表單後 `ssoproxy` 採 Fail-Closed 拒絕登入並記錄 `[SSO_LOGIN_CAPTCHA_UNAVAILABLE]` | ⬜ |

---

## 4. 測試執行指令與紀錄 (Execution & Evidence)

```bash
# 獨立驗證碼服務單元測試
dotnet test captchaservice.Tests/captchaservice.Tests.csproj

# ssoproxy 單元測試
dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj

# 指定單一測試類別
dotnet test captchaservice.Tests/captchaservice.Tests.csproj --filter "FullyQualifiedName~ChallengeServiceTests"
```

* **最近執行結果**：
  * 日期：`2026-12-13`
  * 執行環境：`mcr.microsoft.com/dotnet/sdk:10.0-alpine`
  * 執行範圍：`captchaservice.Tests` + `ssoproxy.Tests`
  * 結果摘要：
    * `captchaservice.Tests`：`Passed: 38, Failed: 0, Skipped: 0`（79 ms）
    * `ssoproxy.Tests`：`Passed: 111, Failed: 0, Skipped: 0`（111 ms）
