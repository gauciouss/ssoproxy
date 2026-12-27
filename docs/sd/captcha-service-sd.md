# 獨立圖形驗證碼服務 系統設計文件 (System Design, SD)

> **Feature Slug：** `captcha-service`  
> **版本 / 日期：** `v1.0` / `2026-12-12`  
> **狀態：** `已定案 (Approved)`  
> **對應文件：**
> - 需求：[../requirements/captcha-service.md](../requirements/captcha-service.md)
> - SA：[../sa/captcha-service-sa.md](../sa/captcha-service-sa.md)
> - 測試案例：[../testing/captcha-service-test-cases.md](../testing/captcha-service-test-cases.md)
> - 專案架構規範：[../../DESIGN.md](../../DESIGN.md) / [../../CODING_GUIDELINE.md](../../CODING_GUIDELINE.md)

---

## 1. 設計方案選擇與取捨 (Design Decision)

| 面向 | 方案比較 | 優缺點與取捨 | 結論 |
| :--- | :--- | :--- | :--- |
| **網路邊界與整合模式** | **方案 A：混合模式（公開產生 + 內部 API Key 驗證）**<br/>方案 B：純 BFF（所有請求經各業務後端轉發） | 方案 A 減少業務後端轉發圖片頻寬與 SSR 耦合，支援 SPA／多系統直連 Nginx 取得驗證碼；同時在 Nginx 顯式阻斷 `/captcha/internal/` 並由應用層強制 `X-Api-Key` + `AppId` 綁定，維持高安全性。 | **選用方案 A** |
| **圖片回傳格式** | **方案 A：單一端點回傳 `ResponseEntity` JSON（含 Base64 `imageDataUrl`）**<br/>方案 B：兩階段（JSON Metadata + 二進位 `image/png` 端點） | 方案 A 一次往返即可取得 `captchaId` 與圖片，避免第二次圖片載入造成額外暫存狀態（不需於 Redis 保存圖片或明文），且與既有 `SsoLogin` 前端流程與 `gd.Core.ResponseEntity` 規範完全一致。 | **選用方案 A** |
| **圖形繪製引擎** | **方案 A：升級版純 C# 零依賴 PNG 繪製引擎**<br/>方案 B：SkiaSharp / SixLabors.ImageSharp + TTF | 方案 A 零商業授權風險（避開 ImageSharp v3+ Split License）、零 Alpine C++ 原生套件依賴，完全相容離線／氣隙環境；透過向量筆畫字型、旋轉傾斜、波紋扭曲與貝茲干擾曲線即可顯著提升視覺品質與防 OCR 強度。 | **選用方案 A** |
| **狀態儲存與限流** | **方案 A：共用現有 Redis Sentinel（`captcha:*` 命名空間隔離）+ Lua 原子限流**<br/>方案 B：獨立 Redis 容器 / 無狀態簽章 Token | 方案 A 支援 Active-Active 多節點與 Sentinel 高可用，並以 `GETDEL` 實現嚴格一次性防重放（無狀態 Token 無法防有效期內重放）；且透過獨立連線字串與鍵前綴，未來可零改碼切換專屬 Redis 叢集。 | **選用方案 A** |
| **多系統組態來源** | **方案 A：`appsettings.json` + 環境變數覆寫 Secret（零 DB 相依）**<br/>方案 B：MSSQL 資料表 + `ssoproxymgr` UI | 方案 A 維持服務極致輕量與零資料庫故障點，部署與水平擴展單純，符合金融級邊界基礎服務定位。 | **選用方案 A** |

---

## 2. 模組架構與受影響檔案 (Component & File Layout)

嚴格遵循 `DESIGN.md` 的 `Controller -> Service -> Repository / Proxy` 分層規範與 `gd.Extensions.AddNamespaceComponents` 自動 DI 慣例（服務實作 `ClassName` 對應 `I{ClassName}`）：

### 2.1 新增專案：`captchaservice/`（.NET 10 Web API，參考 `../gd/gd.csproj`）

| 模組層級 | 檔案路徑 | 異動類型 | 職責說明 |
| :--- | :--- | :--- | :--- |
| **專案與容器** | `captchaservice/captchaservice.csproj` | 新增 | .NET 10 Web API 專案，參考 `gd.csproj`、`StackExchange.Redis`、`NLog.Web.AspNetCore` |
| **專案與容器** | `captchaservice/dockerfile` | 新增 | `dotnet/sdk:10.0-alpine` 建置 -> `dotnet/aspnet:10.0-alpine` 非 root (`$APP_UID`) 執行 |
| **專案與容器** | `captchaservice/Program.cs` | 新增 | NLog、`ForwardedHeaders`、動態 CORS、自動 DI（`AddNamespaceComponents`）、`GlobalExceptionMiddleware`、`/health` |
| **專案與容器** | `captchaservice/appsettings.json`、`nlog.config` | 新增 | 多系統 `CaptchaApps` 組態、預設題型/長度/TTL、限流配額、Redis Sentinel 連線與結構化日誌規則 |
| **Core** | `captchaservice/Core/CaptchaExCode.cs` | 新增 | 繼承 `gd.Core.GDExCode`，定義 `CAP-001` ~ `CAP-010` 專屬錯誤碼 |
| **Core** | `captchaservice/Core/CaptchaOptions.cs` | 新增 | 強型別組態模型（`CaptchaServiceOptions`、`CaptchaAppConfig`、`RateLimitOptions`、`TrustedProxyOptions`） |
| **Controllers** | `captchaservice/Controllers/ChallengeController.cs` | 新增 | 公開端點 `POST /api/v1/challenges`（僅驗證與委派 `IChallengeService`，回傳 `ResponseEntity`） |
| **Controllers** | `captchaservice/Controllers/InternalVerifyController.cs` | 新增 | 內部端點 `POST /internal/v1/challenges/verify`（套用 `ApiKeyAuthFilter`，委派 `IChallengeService`） |
| **Filters / Middleware** | `captchaservice/Middleware/GlobalExceptionMiddleware.cs` | 新增 | 全域攔截 `GDException` 與未預期例外，統一轉為標準 `ResponseEntity` 與對應 HTTP 狀態碼 |
| **Filters / Middleware** | `captchaservice/Filters/ApiKeyAuthFilter.cs` | 新增 | 解析 `X-Api-Key` 並以常數時間比對驗證呼叫端系統身分，將已驗證 `AuthenticatedAppId` 寫入 `HttpContext.Items` |
| **Models** | `captchaservice/Models/GenerateChallengeRequest.cs`、`GenerateChallengeResponse.cs` | 新增 | 公開產生請求／回應 DTO（承載於 `RequestEntity` / `ResponseEntity`） |
| **Models** | `captchaservice/Models/VerifyChallengeRequest.cs`、`VerifyChallengeResponse.cs` | 新增 | 內部驗證請求／回應 DTO |
| **Models** | `captchaservice/Models/ChallengeType.cs`、`RateLimitCheckResult.cs`、`GeneratedChallenge.cs` | 新增 | 題型列舉（`Alphanumeric`、`Math`）與內部領域模型 |
| **Services** | `captchaservice/Services/IAppRegistryService.cs`、`AppRegistryService.cs` | 新增 | 解析與驗證 `AppId`、`Scene`、`ApiKey`、CORS Origins 與每系統題型／TTL／限流參數 |
| **Services** | `captchaservice/Services/IRateLimitService.cs`、`RateLimitService.cs` | 新增 | 應用層雙維度（Client IP + `AppId`）限流邏輯編排，呼叫 `IRateLimitRepository` |
| **Services** | `captchaservice/Services/IChallengeContentGenerator.cs`、`ChallengeContentGenerator.cs` | 新增 | 使用 `RandomNumberGenerator` 產生 `Alphanumeric` 或 `Math` 題目文字與標準化答案 |
| **Services** | `captchaservice/Services/ICaptchaImageRenderer.cs`、`CaptchaImageRenderer.cs` | 新增 | 升級版純 C# 零依賴 PNG 繪製器（向量筆畫字型、旋轉傾斜、波紋扭曲、干擾曲線與噪點） |
| **Services** | `captchaservice/Services/IChallengeService.cs`、`ChallengeService.cs` | 新增 | 核心編排服務：產生挑戰、計算雜湊存 Redis、原子 `GETDEL` 驗證與 `FixedTimeEquals` 比對 |
| **Repository** | `captchaservice/Repository/Redis/ICaptchaRedisConnector.cs`、`CaptchaRedisConnector.cs` | 新增 | Redis Sentinel 連線管理（支援自動故障切換與 `abortConnect=false`） |
| **Repository** | `captchaservice/Repository/Redis/IChallengeRepository.cs`、`ChallengeRepository.cs` | 新增 | 封裝驗證碼挑戰之 Redis `SET` / `GETDEL` 操作，異常轉拋 `GDException(CaptchaExCode.RedisError)` |
| **Repository** | `captchaservice/Repository/Redis/IRateLimitRepository.cs`、`RateLimitRepository.cs` | 新增 | 封裝 Redis Lua 原子固定視窗計數腳本（`INCR` + `EXPIRE` + 剩餘 TTL） |

### 2.2 新增測試專案：`captchaservice.Tests/`（.NET 10 xUnit + Moq）

| 模組 | 檔案路徑 | 異動類型 | 職責說明 |
| :--- | :--- | :--- | :--- |
| **測試專案** | `captchaservice.Tests/captchaservice.Tests.csproj` | 新增 | xUnit + Moq 單元測試專案，參考 `captchaservice.csproj` |
| **單元測試** | `captchaservice.Tests/ChallengeServiceTests.cs` | 新增 | 測試產生、驗證、一次性消耗、跨系統/跨情境隔離、大小寫/空白正規化、Fail-Closed |
| **單元測試** | `captchaservice.Tests/ChallengeContentGeneratorTests.cs` | 新增 | 測試 `Alphanumeric` 安全字元集與長度鉗制、`Math` 題目合法性與非負整數答案 |
| **單元測試** | `captchaservice.Tests/CaptchaImageRendererTests.cs` | 新增 | 測試 PNG 檔案簽章、尺寸、CRC、支援英數與算術符號繪製 |
| **單元測試** | `captchaservice.Tests/AppRegistryServiceTests.cs`、`ApiKeyAuthFilterTests.cs` | 新增 | 測試 `AppId`/`Scene` 白名單、常數時間 API Key 驗證、停用系統與跨 AppId 越權拒絕 |
| **單元測試** | `captchaservice.Tests/RateLimitServiceTests.cs` | 新增 | 測試 IP 與 `AppId` 雙維度限流放行與超限拋出 `GDException`（429） |

### 2.3 修改既有模組：`ssoproxy/`、`ssoproxy.Tests/` 與基礎設施設定

| 專案 / 模組 | 檔案路徑 | 異動類型 | 職責說明 |
| :--- | :--- | :--- | :--- |
| `ssoproxy` | `Proxy/ICaptchaServiceProxy.cs`、`Proxy/CaptchaServiceProxy.cs` | 新增 | 透過 `IHttpClientFactory` 呼叫 `captchaservice` 內部 `POST /internal/v1/challenges/verify`（帶 `X-Api-Key`、逾時控制、轉換例外為 `GDException`） |
| `ssoproxy` | `Services/Auth/ICaptchaService.cs`、`Services/Auth/CaptchaService.cs` | 修改 | 移除本地繪圖與 Redis 直接讀寫，改為委派 `ICaptchaServiceProxy.VerifyAsync(...)`（`VerifyAsync(captchaId, userInput)`） |
| `ssoproxy` | `Services/Auth/CaptchaPngRenderer.cs`、`Services/Auth/CaptchaChallenge.cs` | 刪除 | 抽離至 `captchaservice`，消除重複實作 |
| `ssoproxy` | `Controllers/HomeController.cs` | 修改 | `SsoLogin` 改將公開產生路徑、`appId`、`scene` 透過 `ViewData` 傳給前端；移除 `/Home/Captcha` 端點；`SubmitSsoLogin` 改呼叫新版 `ICaptchaService.ValidateAsync` |
| `ssoproxy` | `Views/Home/SsoLogin.cshtml`、`wwwroot/js/sso-login.js` | 修改 | 登入頁初始化與點擊重整改直接呼叫 Nginx 公開端點 `POST /captcha/api/v1/challenges` 並解析 `ResponseEntity` |
| `ssoproxy` | `Core/SsoProxyCode.cs`、`Program.cs`、`appsettings.json` | 修改 | 新增 `CaptchaServiceUnavailable` 錯誤碼、註冊命名 `HttpClient`（3 秒逾時，不對 `/verify` 自動重試）、新增 `CaptchaService` 組態區段 |
| `ssoproxy.Tests` | `CaptchaServiceTests.cs`、`HomeControllerSsoLoginTests.cs`（等相關測試） | 修改 | 更新單元測試以 Mock `ICaptchaServiceProxy`，驗證正常通過、失敗與 Fail-Closed 行為 |
| `f5-config` | `f5-config/f5-ltm.conf` | 修改 | 新增 `upstream captcha_service_pool`、`limit_req_zone`、僅公開 `/captcha/api/v1/challenges`，顯式 `return 403` 阻斷 `/captcha/internal/` |
| 根目錄 | `docker-compose.yml`、`.env.example` | 修改 | 新增 `sso-poc-captcha` 容器（`172.31.254.13`）、新增 `CAPTCHA_SSOPROXY_API_KEY` 等環境變數並注入 `sso-poc-proxy1/2` 與 `sso-poc-captcha` |

---

## 3. 資料模型與儲存設計 (Data & Cache Design)

### 3.1 資料庫 Schema（SQL Server）
* **無**（本服務設計為零資料庫相依，所有系統白名單與參數由組態檔與環境變數驅動）。

### 3.2 Redis Key 設計（共用 Redis Sentinel，以 `captcha:` 獨立前綴隔離）

| 編號 | Key Pattern | Data Type | TTL | Value 格式與清理策略 |
| :--- | :--- | :--- | :--- | :--- |
| `DATA-01` | `captcha:challenge:{appId}:{scene}:{captchaId}` | String | 依系統設定 `30`～`600` 秒（預設 `180` 秒） | Value 為 64 字元大寫 Hex：`SHA-256("{appId}:{scene}:{captchaId}:{normalizedAnswer}")`。驗證時以原子 `GETDEL` 讀取並立即刪除；未驗證者由 Redis TTL 自動過期清除。 |
| `DATA-02` | `captcha:rl:ip:{clientIp}:{windowBucket}` | String (Int Counter) | `windowSeconds`（預設 `60` 秒） | 單一來源 IP 於當前時間視窗之產生請求計數。使用 Lua 腳本原子執行 `INCR` 並於計數為 1 時設定 `EXPIRE`，時間到自動過期。 |
| `DATA-03` | `captcha:rl:app:{appId}:{windowBucket}` | String (Int Counter) | `windowSeconds`（預設 `60` 秒） | 單一 `appId` 於當前時間視窗之產生請求總計數。同上採用 Lua 原子遞增與自動過期。 |

> **限流 Lua 腳本（原子計數 + 回傳剩餘秒數）：**
> ```lua
> local current = redis.call('INCR', KEYS[1])
> if current == 1 then
>     redis.call('EXPIRE', KEYS[1], tonumber(ARGV[1]))
> end
> local ttl = redis.call('TTL', KEYS[1])
> return { current, ttl }
> ```
> 若 `current > limit`，立即拒絕請求並將 `Retry-After` 設為 `max(ttl, 1)`。

---

## 4. API 契約設計 (API Contracts)

所有業務 API 皆嚴格遵循 `DESIGN.md` 第 3.1 節之 `gd.Core.RequestEntity` 與 `gd.Core.ResponseEntity` 格式（JSON 採預設 camelCase 序列化）。

### `API-01`：`POST /api/v1/challenges`（公開產生圖形驗證碼，對應 `UC-01`）
* **對外路徑（經 Nginx）：** `POST /captcha/api/v1/challenges`
* **認證與中介軟體：** 匿名存取 + 動態 CORS 白名單 + Nginx IP `limit_req` + 應用層 Redis 雙維度限流（Client IP & `AppId`）
* **Response Headers：**
  * `Cache-Control: no-store, no-cache, max-age=0`
  * `Pragma: no-cache`
  * 限流時附加 `Retry-After: <seconds>`
* **Request Body（`RequestEntity<GenerateChallengeRequest>`）：**
  ```json
  {
    "header": {},
    "body": {
      "appId": "ssoproxy",
      "scene": "login"
    }
  }
  ```
  * `appId`（必填）：已註冊系統識別碼（如 `"ssoproxy"`）。
  * `scene`（選填）：使用情境（如 `"login"`）；若省略或空白則自動套用該系統的 `DefaultScene`。
* **Response Body（`200 OK` - `ResponseEntity`）：**
  ```json
  {
    "header": {
      "code": "00-000",
      "message": "成功",
      "execTime": 8.42
    },
    "body": {
      "captchaId": "a3f5e9c1b2d448e9910fa8c7e12d3b44",
      "imageDataUrl": "data:image/png;base64,iVBORw0KGgoAAA...",
      "expiresInSeconds": 180,
      "challengeType": "Alphanumeric"
    }
  }
  ```

---

### `API-02`：`POST /internal/v1/challenges/verify`（內部一次性驗證校驗，對應 `UC-02`）
* **對外存取限制：** **僅限內部網路**（`http://sso-poc-captcha:8080/internal/v1/challenges/verify`）；Nginx 對 `/captcha/internal/` 顯式回傳 `403 Forbidden`。
* **認證與中介軟體：** `ApiKeyAuthFilter` 強制驗證 `X-Api-Key` Header（常數時間比對），並驗證 `AuthenticatedAppId == body.appId`。
* **Request Headers：**
  * `Content-Type: application/json`
  * `X-Api-Key: <system-specific-api-key>`（必填）
* **Request Body（`RequestEntity<VerifyChallengeRequest>`）：**
  ```json
  {
    "header": {},
    "body": {
      "appId": "ssoproxy",
      "scene": "login",
      "captchaId": "a3f5e9c1b2d448e9910fa8c7e12d3b44",
      "userInput": "7K9P"
    }
  }
  ```
* **Response Body（`200 OK` - `ResponseEntity`，驗證成功）：**
  ```json
  {
    "header": {
      "code": "00-000",
      "message": "成功",
      "execTime": 3.15
    },
    "body": {
      "verified": true
    }
  }
  ```
* **Response Body（`200 OK` - `ResponseEntity`，答案錯誤／已過期／不存在／已消耗）：**
  ```json
  {
    "header": {
      "code": "CAP-004",
      "message": "圖形驗證碼無效或已過期",
      "execTime": 2.91
    },
    "body": {
      "verified": false
    }
  }
  ```
  > **設計說明**：正常完成比對但未通過時，回傳 HTTP `200 OK` 搭配 `header.code = "CAP-004"` 與 `body.verified = false`（統一訊息避免暴露挑戰存在與否），讓呼叫端清楚區分「使用者答錯/過期（業務失敗）」與「系統鑑權錯誤 401/403 或服務/Redis 故障 503（觸發 Fail-Closed 異常流程）」。

---

### `API-03`：`GET /health`（內部健康檢查）
* **認證與存取：** 僅內部容器健康檢查使用（Nginx 不對外轉發）。
* **Response（`200 OK`）：**
  ```json
  {
    "status": "Healthy"
  }
  ```

---

## 5. 升級版純 C# 零依賴 PNG 繪製引擎設計

於 `captchaservice/Services/CaptchaImageRenderer.cs` 實作純託管 C# 繪製器，零外部套件與系統字型依賴：

1. **畫布與色彩設計**：
   * 預設尺寸：`160 x 52` px（24-bit RGB PNG，純 C# zlib + CRC32 編碼）。
   * 淺色隨機漸層背景（RGB 範圍 `236~252`），確保高對比度與可讀性。
2. **高解析筆畫字型（Glyph Set）**：
   * 內建高清晰度向量筆畫／較大尺寸點陣字型（相較舊版 5x7 升級為平滑粗筆畫繪製），涵蓋：
     * 英數安全集：`2-9`、`A-H`、`J-N`、`P-Z`（排除 `0`、`O`、`1`、`I`）。
     * 算術專用字元：`0`、`1`、`+`、`-`、`=`、`?`（僅供 `Math` 題型繪製算式使用，如 `12 - 5 = ?`）。
3. **防 OCR 幾何與干擾效果（由 `RandomNumberGenerator` 驅動）**：
   * **字元獨立微旋轉與錯切（Shear）**：每字元隨機傾斜（約 `-14° ~ +14°`）與垂直抖動（`±5px`），隨機深色文字調色盤。
   * **全圖微幅正弦波紋扭曲（Wave Warp）**：對繪製完成的文字圖層套用低振幅正弦位移，破壞固定模板 OCR 切分，同時維持人眼高度可辨識。
   * **干擾元素**：3～5 條隨機二次貝茲曲線／斜線（淺至中色階）、隨機微粒噪點與空心小圓圈干擾，不遮擋主筆畫辨識度。

---

## 6. 關鍵時序圖 (Sequence Diagrams)

### `SEQ-01`：瀏覽器載入 `SsoLogin` 並公開取得／重整驗證碼（對應 `UC-01`、`UC-03`）

```mermaid
sequenceDiagram
    autonumber
    actor User as 瀏覽器 / WebView
    participant Nginx as F5 / Nginx LB
    participant SSO as ssoproxy<br/>(HomeController)
    participant CapCtrl as captchaservice<br/>(ChallengeController)
    participant CapSvc as ChallengeService
    participant Redis as Redis Sentinel

    User->>Nginx: GET /Home/SsoLogin?returnUrl=/...
    Nginx->>SSO: 轉發至 SsoLogin
    SSO-->>User: 200 OK (SsoLogin.cshtml + data-captcha-endpoint="/captcha/api/v1/challenges")

    User->>Nginx: POST /captcha/api/v1/challenges { body: { appId: "ssoproxy", scene: "login" } }
    Nginx->>Nginx: 檢查 Nginx IP limit_req
    Nginx->>CapCtrl: 轉發 POST /api/v1/challenges (+ X-Forwarded-For)
    CapCtrl->>CapSvc: GenerateChallengeAsync(request, clientIp)
    CapSvc->>CapSvc: 驗證 appId & scene 白名單
    CapSvc->>Redis: Lua 限流檢核 (DATA-02 IP + DATA-03 AppId)
    Redis-->>CapSvc: 未超限
    CapSvc->>CapSvc: 產生題目/答案 + 128-bit captchaId + 計算 SHA-256 雜湊
    CapSvc->>Redis: SET captcha:challenge:ssoproxy:login:{id} {hash} EX 180
    Redis-->>CapSvc: OK
    CapSvc->>CapSvc: CaptchaImageRenderer.Render(displayText)
    CapSvc-->>CapCtrl: GenerateChallengeResponse
    CapCtrl-->>User: 200 OK ResponseEntity (Cache-Control: no-store)
```

### `SEQ-02`：`ssoproxy` 提交登入並呼叫內部驗證端點（對應 `UC-02`、`UC-03`）

```mermaid
sequenceDiagram
    autonumber
    actor User as 瀏覽器 / WebView
    participant SSO as ssoproxy<br/>(HomeController)
    participant SsoCapSvc as ssoproxy<br/>(CaptchaService + Proxy)
    participant VerifyCtrl as captchaservice<br/>(InternalVerifyController + ApiKeyAuthFilter)
    participant CapSvc as ChallengeService
    participant Redis as Redis Sentinel

    User->>SSO: POST /Login/SubmitSsoLogin (username, password, captchaId, captchaInput)
    SSO->>SsoCapSvc: ValidateAsync(captchaId, captchaInput)
    SsoCapSvc->>VerifyCtrl: POST /internal/v1/challenges/verify<br/>Header: X-Api-Key
    VerifyCtrl->>VerifyCtrl: ApiKeyAuthFilter 常數時間驗證 X-Api-Key -> AuthenticatedAppId
    VerifyCtrl->>CapSvc: VerifyChallengeAsync(request, authenticatedAppId)
    CapSvc->>CapSvc: 檢查 authenticatedAppId == request.appId & scene & captchaId 格式
    CapSvc->>Redis: GETDEL captcha:challenge:ssoproxy:login:{captchaId}
    Redis-->>CapSvc: storedHashHex (或 null)
    CapSvc->>CapSvc: 正規化 userInput + SHA-256 + FixedTimeEquals
    CapSvc-->>VerifyCtrl: VerifyChallengeResponse (verified: true/false)
    VerifyCtrl-->>SsoCapSvc: 200 OK ResponseEntity
    SsoCapSvc-->>SSO: true / false (異常時拋出 GDException -> Fail-Closed)

    alt verified == true
        SSO->>SSO: 執行 LoginService.AuthenticateAsync -> 核發 Cookie -> Redirect(safeReturnUrl)
    else verified == false
        SSO-->>User: Redirect /Home/SsoLogin (TempData: 圖形驗證碼錯誤或已過期)
    else 服務不可用 / 逾時 / 503
        SSO-->>User: Redirect /Home/SsoLogin (TempData: 驗證碼服務暫時無法使用，請稍後再試！)
    end
```

---

## 7. 例外處理、錯誤碼與日誌規範 (Errors & Observability)

### 7.1 `CaptchaExCode` 錯誤碼對照表（繼承 `gd.Core.GDExCode`）

所有錯誤皆須透過 `gd.Core.GDException` 拋出，並由 `GlobalExceptionMiddleware` 轉換為標準 `ResponseEntity`（保留執行耗時 `execTime`）：

| 編號 | Error Code (`CaptchaExCode`) | HTTP Status | 觸發條件 | 日誌前綴 / 等級 |
| :--- | :--- | :--- | :--- | :--- |
| `ERR-01` | `CAP-001` (`InvalidAppId`) | `400 Bad Request` | `appId` 空白、未註冊或已停用 | `[CAPTCHA_GEN_REJECTED]` / `Warn` |
| `ERR-02` | `CAP-002` (`InvalidScene`) | `400 Bad Request` | `scene` 不在該系統的 `AllowedScenes` 白名單中 | `[CAPTCHA_GEN_REJECTED]` / `Warn` |
| `ERR-03` | `CAP-003` (`RateLimitExceeded`) | `429 Too Many Requests` | 超過 Client IP 或 `AppId` 應用層限流配額（附加 `Retry-After`） | `[CAPTCHA_RATE_LIMITED]` / `Warn` |
| `ERR-04` | `CAP-004` (`VerificationFailed`) | `200 OK` | 驗證失敗（答案錯誤、不存在、已過期、已消耗或格式無效） | `[CAPTCHA_VERIFY_FAIL]` / `Info` |
| `ERR-05` | `CAP-005` (`MissingOrInvalidApiKey`) | `401 Unauthorized` | 內部端點缺少 `X-Api-Key` 或金鑰無效 | `[CAPTCHA_AUTH_FAIL]` / `Warn` |
| `ERR-06` | `CAP-006` (`AppIdMismatch`) | `403 Forbidden` | `X-Api-Key` 所屬 `AppId` 與請求 `body.appId` 不一致或系統停用 | `[CAPTCHA_AUTH_FAIL]` / `Warn` |
| `ERR-07` | `CAP-007` (`InvalidRequestPayload`) | `400 Bad Request` | JSON 無法反序列化或缺少必填 `body` | `[CAPTCHA_BAD_REQUEST]` / `Warn` |
| `ERR-08` | `CAP-008` (`RedisUnavailable`) | `503 Service Unavailable` | Redis 讀寫／限流腳本執行發生連線或逾時例外 | `[CAPTCHA_REDIS_ERROR]` / `Error` |
| `ERR-09` | `CAP-009` (`RenderFailed`) | `500 Internal Server Error` | PNG 繪製過程發生非預期錯誤 | `[CAPTCHA_RENDER_ERROR]` / `Error` |
| `ERR-10` | `99-999` (`GDExCode.UnknownError`) | `500 Internal Server Error` | 未預期系統例外由 `GlobalExceptionMiddleware` 兜底攔截 | `[CAPTCHA_GLOBAL_CRASH]` / `Error` |

> **`ssoproxy` 端新增錯誤碼（`SsoProxyCode`）：**
> * `CaptchaServiceUnavailable = new("SSO-008", "驗證碼服務暫時無法使用，請稍後再試")`：當 `CaptchaServiceProxy` 發生 HTTP 連線失敗、逾時、401/403/5xx 或回應格式異常時拋出，觸發 `HomeController.SubmitSsoLogin` 的 Fail-Closed 分支。

### 7.2 開發三鐵律與日誌／機敏防護
* **方法追蹤 (`gd.Util.Profiler`)**：`Controller`、`Service`、`Repository`、`Proxy` 每個公開方法皆於入口呼叫 `profiler.StartLog(...)`，於正常回傳前呼叫 `profiler.StopLog(...)`，於 `catch` 區塊記錄例外後轉拋 `GDException`。
* **工具優先 (`gd.Util`)**：空值與空白字串檢核優先採用 `gd.Util.StringUtil.IsNullOrWhiteSpace(...)`。
* **日誌前綴規範**：
  * `[CAPTCHA_GEN_OK]` / `[CAPTCHA_GEN_REJECTED]` / `[CAPTCHA_RATE_LIMITED]`
  * `[CAPTCHA_VERIFY_OK]` / `[CAPTCHA_VERIFY_FAIL]` / `[CAPTCHA_AUTH_FAIL]`
  * `[CAPTCHA_REDIS_ERROR]` / `[CAPTCHA_GLOBAL_CRASH]`
* **機敏遮罩紅線**：
  * **嚴禁**於任何日誌等級記錄驗證碼明文答案、答案雜湊或 `X-Api-Key`（Header 記錄一律遮罩為 `"[REDACTED]"`）。

---

## 8. 設定變更與部署注意事項 (Configuration & Rollout)

### 8.1 `captchaservice/appsettings.json` 範例結構

```json
{
  "ConnectionStrings": {
    "Redis": ""
  },
  "CaptchaService": {
    "TrustedProxies": [
      "172.31.254.10",
      "127.0.0.1"
    ],
    "RateLimit": {
      "WindowSeconds": 60,
      "IpLimitPerWindow": 30
    },
    "Apps": [
      {
        "AppId": "ssoproxy",
        "Enabled": true,
        "ApiKey": "",
        "DefaultScene": "login",
        "AllowedScenes": [ "login" ],
        "ChallengeType": "Alphanumeric",
        "CodeLength": 4,
        "ExpirySeconds": 180,
        "AppLimitPerWindow": 300,
        "AllowedOrigins": [
          "http://test.gd.com",
          "http://test1.gd.com",
          "http://test2.gd.com",
          "http://localhost"
        ]
      }
    ]
  }
}
```
> 實務部署時，`ApiKey` 與 `ConnectionStrings__Redis` 一律透過環境變數注入（例如 `CaptchaService__Apps__0__ApiKey=${CAPTCHA_SSOPROXY_API_KEY}`），禁止將真實金鑰提交至版控。

### 8.2 `ssoproxy` 新增組態區段

```json
{
  "CaptchaService": {
    "PublicGeneratePath": "/captcha/api/v1/challenges",
    "InternalBaseUrl": "http://sso-poc-captcha:8080",
    "AppId": "ssoproxy",
    "Scene": "login",
    "ApiKey": "",
    "TimeoutSeconds": 3
  }
}
```
* **重要容錯規則**：`CaptchaServiceProxy` 呼叫 `POST /internal/v1/challenges/verify` **不可設定自動重試**（因底層為非冪等 `GETDEL`），逾時設為 `3` 秒，失敗即拋出 `GDException(SsoProxyCode.CaptchaServiceUnavailable)` 執行 Fail-Closed。

### 8.3 Nginx (`f5-config/f5-ltm.conf`) 路由與限流設定

```nginx
limit_req_zone $binary_remote_addr zone=captcha_gen_ip:10m rate=10r/m;

upstream captcha_service_pool {
    server sso-poc-captcha:8080 max_fails=2 fail_timeout=5s;
}

# 內部驗證端點嚴格禁止外部存取
location ^~ /captcha/internal/ {
    return 403;
}

# 僅對外開放公開產生端點並施加第一層 IP 限流
location = /captcha/api/v1/challenges {
    limit_req zone=captcha_gen_ip burst=10 nodelay;
    limit_req_status 429;

    proxy_pass http://captcha_service_pool/api/v1/challenges;
    proxy_set_header Host $host;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_connect_timeout 3s;
    proxy_read_timeout 10s;
}
```

### 8.4 Docker Compose 與 `.env.example` 異動
* 新增服務 `sso-poc-captcha`：
  * 固定內部 IP：`172.31.254.13`（位於 `sso-poc-secure-net`），不對宿主機暴露公開 Port（外部統一經由 `sso-poc-nginx` 存取公開路徑）。
  * `healthcheck`：`wget -q --spider http://127.0.0.1:8080/health || exit 1`。
  * `depends_on`：`sso-poc-sentinel1`、`sso-poc-sentinel2`、`sso-poc-sentinel3`。
* `sso-poc-nginx` 新增 `depends_on: sso-poc-captcha (condition: service_healthy)`。
* `sso-poc-proxy1` / `sso-poc-proxy2` 注入 `CaptchaService__InternalBaseUrl`、`CaptchaService__ApiKey=${CAPTCHA_SSOPROXY_API_KEY}`、`CaptchaService__PublicGeneratePath=/captcha/api/v1/challenges`。
* `.env.example` 新增 `CAPTCHA_SSOPROXY_API_KEY=<32+ chars random secret>`。

### 8.5 上線與回滾策略 (Rollout & Rollback)
* **上線順序**：先啟動 `sso-poc-captcha` 並確認 `/health` 通過 -> 更新並重載 Nginx 設定 -> 更新 `sso-poc-proxy1/2`。
* **回滾策略**：由於無 SQL Schema 變更且 Redis Key 完全獨立（`captcha:*` 與舊 `ssoproxy:captcha:*` 互不干擾），若需緊急回滾，僅需切回舊版 `ssoproxy` 映像檔與舊版 `f5-ltm.conf` 並停止 `sso-poc-captcha` 容器即可，不影響既有使用者 SSO Session。
