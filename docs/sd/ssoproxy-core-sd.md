# SSO Proxy 核心邊緣防禦與代理系統 系統設計文件 (System Design, SD)

> **Feature Slug：** `ssoproxy-core`  
> **版本 / 日期：** `v2.3.0` / `2026-12-29`  
> **狀態：** `已定案 (Approved)`  
> **說明：** 本文件由原 `ssoproxy/README.md`（v2.3.0）拆出之系統設計內容，完整保留技術選型、元件實作、管線順序、API 與標頭契約、時序圖、Docker 服務拓撲與 `appsettings.json` 參數規格。  
> **關聯文件：**
> - 系統分析（SA）：[../sa/ssoproxy-core-sa.md](../sa/ssoproxy-core-sa.md)
> - 串接指南與範例：[../../ssoproxy/README.md](../../ssoproxy/README.md)
> - 專案架構規範：[../../DESIGN.md](../../DESIGN.md) / [../../CODING_GUIDELINE.md](../../CODING_GUIDELINE.md)
> - 專題 SD：[token-management-sd.md](./token-management-sd.md)、[captcha-service-sd.md](./captcha-service-sd.md)、[refresh-token-sd.md](./refresh-token-sd.md)

---

## 1. 技術堆疊與 ASP.NET Core 處理管線設計 (Tech Stack & Pipeline)

### 1.1 技術選型
* **開發框架**：ASP.NET Core MVC on .NET 10
* **反向代理**：YARP（Yet Another Reverse Proxy）
* **快取與 HA**：Redis 7.2 + Redis Sentinel
* **資料庫**：SQL Server 2022（YARP 動態路由設定與 DAO 持久化）
* **容器基底**：Alpine Linux / `dotnet:10.0-alpine`
* **日誌框架**：NLog + 結構化 JSON Console Output
* **測試框架**：xUnit

### 1.2 中介軟體管線順序
依據 [Program.cs](../../ssoproxy/Program.cs) 註冊順序，所有經上游負載平衡器進入 `ssoproxy` 的 HTTP 請求依下列管線處理：

```text
UseForwardedHeaders (還原受信任代理轉傳之 X-Forwarded-For / X-Forwarded-Proto)
    -> SecurityHeadersMiddleware (回應階段移除伺服器指紋並補齊安全標頭)
        -> [選用] UseHsts / UseHttpsRedirection
            -> UseStaticFiles (ssoproxy 本機 wwwroot 靜態資源)
                -> UseRouting (先行解析 endpoint / YARP Route Metadata)
                    -> SecurityFilterMiddleware (全域 SQL Injection / XSS 掃描)
                        -> GlobalDefenseMiddleware (白名單放行、Token 驗證、分流與標頭改寫)
                            -> MapControllerRoute / API Controllers (本機端點優先)
                            -> MapReverseProxy (YARP 依動態路由轉發至受保護網站或後方 API)
                            -> MapHealthChecks("/health")
```

**路由優先權原則**：
1. **本機端點優先**：登入／登出頁（`/Home/*`、`/Login/SubmitSsoLogin`、`/Logout`）、認證與使用者資訊 API（`/api/Auth/*`、`/api/Token`）、管理熱更新端點（`/api/Mgr/*`）、健康檢查（`/health`）及 `ssoproxy` 自身 `wwwroot` 靜態檔，皆於本機直接回應，不會被 YARP 轉發至下游。
2. **YARP 動態路由分派**：未命中本機 Controller 的請求，通過安全與認證檢查後進入 `MapReverseProxy()`。

---

## 2. 模組架構與元件實作對照 (Component & File Layout)

| 元件 | 實作位置 | 職責說明 |
| :--- | :--- | :--- |
| Web Host / Pipeline | [ssoproxy/Program.cs](../../ssoproxy/Program.cs) | 註冊 MVC、YARP、Redis、Service、Antiforgery、DataProtection、ForwardedHeaders 與全域 Middleware |
| 安全過濾器 | [ssoproxy/Middleware/SecurityFilterMiddleware.cs](../../ssoproxy/Middleware/SecurityFilterMiddleware.cs) | 入口層掃描 `Path`、`QueryString`、`Header`、`Cookie`、`Form`，攔截 SQL Injection / XSS |
| 全域防禦 | [ssoproxy/Middleware/GlobalDefenseMiddleware.cs](../../ssoproxy/Middleware/GlobalDefenseMiddleware.cs) | Token 驗證、路徑白名單、路由層級驗證策略放行、API/整頁分流（`401 + SSO-003` vs 3B 無感續期）、憑證隔離與 `X-User-Info` 注入 |
| 安全回應標頭 | [ssoproxy/Middleware/SecurityHeadersMiddleware.cs](../../ssoproxy/Middleware/SecurityHeadersMiddleware.cs) | 移除 `Server` / `X-Powered-By` 並補齊 `X-Content-Type-Options`、`X-Frame-Options`、`Referrer-Policy`、`Permissions-Policy` 與 CSP |
| 路徑驗證 | [ssoproxy/Services/PathValidatorService.cs](../../ssoproxy/Services/PathValidatorService.cs) | 預編譯 `SsoWhitelist` 正規表示式，處理登入綠色通道與全域靜態白名單 |
| 路由驗證策略 | [ssoproxy/Services/Auth/RouteAuthPolicyService.cs](../../ssoproxy/Services/Auth/RouteAuthPolicyService.cs) | 依命中之 YARP Route Metadata 評估 `require_token` 與 `bypass_path_patterns`（100ms 逾時保護與 Fail-Closed），並提供儲存／發佈前 Regex 語法檢核 |
| Cookie 與 CSRF 工具 | [ssoproxy/Services/Auth/SsoCookieHelper.cs](../../ssoproxy/Services/Auth/SsoCookieHelper.cs) / [CookieCsrfValidator.cs](../../ssoproxy/Services/Auth/CookieCsrfValidator.cs) | 管理 `sso_token` / `sso_refresh_token` / `__Host-` 讀寫、剝離、Cookie 自動修復與同源 CSRF 驗證 |
| 登入服務 | [ssoproxy/Services/Auth/LoginService.cs](../../ssoproxy/Services/Auth/LoginService.cs) | 驗證帳密、產生登入結果與雙憑證 |
| Token 服務 | [ssoproxy/Services/Auth/TokenService.cs](../../ssoproxy/Services/Auth/TokenService.cs) | JWE（`dir` + `A256GCM`）簽發與解密、Refresh Token 原子輪換、10s 寬限期與 Reuse Detection |
| DAO 範本 | [ssoproxy/Repository/DaoTemplate.cs](../../ssoproxy/Repository/DaoTemplate.cs) | 依資料庫抽象方式包裝參數與 SQL 執行 |
| SQL / XSS 防護 | [ssoproxy/Repository/SqlInjectionGuard.cs](../../ssoproxy/Repository/SqlInjectionGuard.cs) | `IsRequestValueSuspicious` 統一執行 SQL Injection 與 XSS 檢測及參數清理 |
| YARP 代理組態 | [ReverseProxyConfigService.cs](../../ssoproxy/Services/Proxy/ReverseProxyConfigService.cs) / [DynamicProxyConfigProvider.cs](../../ssoproxy/Proxy/DynamicProxyConfigProvider.cs) / [ReverseProxySqlConfigLoader.cs](../../ssoproxy/Repository/Proxy/ReverseProxySqlConfigLoader.cs) | 啟動時自 SQL Server 載入路由／叢集／目的地（並以 Redis 快取備援），支援經由 `/api/Mgr/publish` 熱更新記憶體路由 |
| DB Schema | [database-config/schema.sql](../../database-config/schema.sql) | 提供 Idempotent 升級語句補齊 `require_token` 與 `bypass_path_patterns` 欄位 |

### 2.1 安全過濾實作重點（`SecurityFilterMiddleware` / `SqlInjectionGuard`）
* **掃描來源**：`Path`（如 `/health`、`/login`、`/api/*`）、`QueryString`（如 `?q=...`、`?redirect=...`）、`Header`（`Accept`、`User-Agent`、`Authorization` 等，避免誤判 `text/html, */*`）、`Cookie`、`Form`（含登入表單與表單 payload）。
* **SQL Injection 規則**：`OR 1=1`、`UNION SELECT`、`DROP TABLE`、`DELETE FROM`、`WAITFOR`、`DECLARE`、`EXEC`、惡意註解 `--`、`/* */`、邊界條件與控制字元。
* **XSS 規則**：`<script>`、`<img onerror>`、`javascript:`、`vbscript:`、`onload=` 等事件型攻擊向量。
* **阻斷行為**：命中可疑輸入立即回傳 `400 Bad Request`。

### 2.2 免驗證綠色通道清單（`PathValidatorService`）
* 登入／登出與認證端點：`/Home/SsoLogin`、`/Home/Error`、`/Home/SubmitSsoLogin`、`/Login/SubmitSsoLogin`、`/Logout`、`/api/Token`、`/api/auth`、`/api/auth/token`、`/api/auth/refresh`、`/api/auth/logout`、`/api/auth/me`（含尾端斜線變體）。
  * `/api/auth/me` 由 `AuthController.Me()` 直接驗證 Cookie 或 `Authorization: Bearer`，避免 Middleware 提早移除 `Authorization` Header。
* 靜態資源前綴：`/css/`、`/js/`、`/lib/`。
* 全域 `SsoWhitelist`（於 `appsettings.json` 定義，不分大小寫 Regex）。
* `BypassIP`（由 `BypassIpFilter.IsIpAllowed` 精確 IP 比對）。
* 路由層級策略（透過 `UseRouting()` 先行解析 `context.GetEndpoint()` 取得 `RouteConfig.Metadata`）：`require_token = false`（記錄 `[SSO_ROUTE_PUBLIC_BYPASS]`）或 `bypass_path_patterns` 命中（記錄 `[SSO_ROUTE_PATTERN_BYPASS]`）。

---

## 3. 資料模型、快取與下游標頭改寫契約 (Data & Header Contracts)

### 3.1 資料庫 Schema（`DATA-01`）
* **`dbo.proxy_route`**：包含 `match_hosts`、`match_path`、`route_order`、`require_token`（預設 `true` 全保護）、`bypass_path_patterns`（每行一筆 Regex）。
* **`dbo.proxy_destination`**：定義各叢集之下游目的地節點。
* 既有資料庫可執行 [database-config/schema.sql](../../database-config/schema.sql) 內的 Idempotent 升級語句補齊欄位。

### 3.2 Redis 快取設計（`DATA-02`）
| 編號 | Key Pattern | Data Type | TTL | 用途與說明 |
| :--- | :--- | :--- | :--- | :--- |
| `DATA-02` | `ssoproxy:reverseproxy:config` | String (JSON) | `1440m`（`ReverseProxyCache:ExpiryMinutes`） | YARP 反向代理組態快取快照，啟動或重載無法連線 DB 時作為備援來源 |

> Access Token、Refresh Token、寬限期與 Family 追蹤集合之 Redis Key 設計請參閱 [token-management-sd.md](./token-management-sd.md) 與 [refresh-token-sd.md](./refresh-token-sd.md)。

### 3.3 轉發下游標頭與 Cookie 改寫契約

| 方向 | 對象 Header / Cookie | Proxy 處置行為 | 設計目的與下游影響 |
| :--- | :--- | :--- | :--- |
| **轉發下游 (Request)** | `X-User-Info` | **新增／覆寫**為 Redis 對應之使用者 JSON（公開路由策略放行時**一律移除**外部偽造值） | 下游網站與 API 直接解析身分，無需 JWE 金鑰或直連 Redis |
| **轉發下游 (Request)** | `Authorization` | **一律移除** | 防止原始 JWE Access Token 洩漏至下游日誌或第三方服務 |
| **轉發下游 (Request)** | `sso_refresh_token` / `__Host-sso_refresh_token` | **自 `Cookie` Header 完全剝離（BR-09）** | 確保長效 Refresh Token 僅存於瀏覽器與 `ssoproxy` 邊界 |
| **轉發下游 (Request)** | `sso_token` / `__Host-sso_token` | **保留並維持有效值**：偵測同名 Cookie 並存時僅保留有效值並下發刪除舊 Host-Only Cookie 指令（`[SSO_COOKIE_HEAL]`）；3B 續期成功時同步改寫當次 `Cookie` Header 為新簽發值 | 確保 Nuxt SSR 等下游於同一筆請求內即讀到最新有效 `sso_token` |
| **回傳用戶端 (Response)** | 安全回應標頭（`SecurityHeadersMiddleware`） | 一律移除 `Server`、`X-Powered-By`；強制設定 `X-Content-Type-Options: nosniff`；僅在下游未自訂時補上 `X-Frame-Options`（`DENY`）、`Referrer-Policy`、`Permissions-Policy`、`ProxyContentSecurityPolicy`（`frame-ancestors 'none'`） | 防範 Clickjacking / MIME Sniffing，同時不覆寫下游網站自訂 CSP |

#### `X-User-Info` JSON Payload 範例（對齊目前 `LoginService.cs` 輸出格式）
```json
[
  {
    "ID": "Y789000130",
    "Accounts": {
      "STK": [{ "acno": "7000307", "bhno": "9228", "name": "STK帳號" }],
      "OSB": [{ "acno": "20009103003", "bhno": "9228", "name": "OSB帳號" }]
    }
  }
]
```

---

## 4. 關鍵端點契約與三種整合模式 (API Contracts & Integration Patterns)

### 4.1 關鍵本機端點速查
| 編號 | Method & Path | 認證方式 | 說明 |
| :--- | :--- | :--- | :--- |
| `API-01` | `POST /api/auth/token`（相容 `/api/Token`） | 匿名（帳密） | 簽發雙憑證，回傳 `ResponseEntity`（`token`, `refreshToken`, `expiresInMinutes`, `refreshExpiresInMinutes`, `refreshExpiresAtUtc`） |
| `API-02` | `GET /api/auth/Me`（不分大小寫） | Cookie 或 `Bearer` | 查詢目前驗證使用者資訊；過期回 `401 + SSO-003`，無效回 `401 + SSO-001` |
| `API-03` | `POST /api/auth/refresh` | Body `refreshToken` 或 Cookie（同源 CSRF） | 顯式輪換雙憑證；Cookie 模式不回傳明文 `refreshToken` |
| `API-04` | `POST /api/auth/logout` | `Bearer` 或 Cookie（同源 CSRF） | 撤銷該筆工作階段所屬 `familyId` 並清除雙 Cookie |
| `API-05` | `GET /Home/SsoLogin` / `POST /Login/SubmitSsoLogin` | 匿名（Antiforgery + Captcha） | 瀏覽器統一登入頁與表單提交，簽發 `HttpOnly` 雙 Cookie 並導回 `returnUrl` |
| `API-06` | `POST /api/Mgr/publish` | `BypassIP` 白名單 | 驗證並熱更新記憶體中的 YARP 路由與目的地 |
| `API-07` | `GET /health` | 匿名 | 健康檢查端點 |

### 4.2 三種常見整合模式
* **模式 A — 靜態網站 / SPA 前端（以 `target-web1` 為例）**：
  * `sso_token` 與 `sso_refresh_token` 均為 `HttpOnly` Cookie，JS 無法直接讀取。
  * 前端載入後以同源 `GET /api/Auth/Me`（`credentials: "same-origin"`）查詢登入者。
  * API 或 `/api/Auth/Me` 回傳 `401 + SSO-003` 時，發起無 Body 的同源 `POST /api/auth/refresh` 更新雙 Cookie 後重試原請求。
  * 登出呼叫 `POST /api/Auth/logout`，撤銷整條 `familyId` 並導向 `/Home/SsoLogin`。
* **模式 B — SSR 網站（以 Nuxt 3 `target-web3` 為例）**：
  * 整頁導覽時若 Access Cookie 已過期，`GlobalDefenseMiddleware` 自動執行 **3B 現場無感續期**，同步更新當次請求之 `X-User-Info` 與 `Cookie` Header。
  * SSR 伺服器端可直接信任來自內網 `ssoproxy` 的 `X-User-Info`，或轉帶當次 `Cookie` 呼叫 `GET /api/auth/Me`（`target-web3` 另搭配 `/api/session/check` 輔助判斷 `HttpOnly` Cookie 存在性）。
  * 設定 `SsoCookieDomain`（如 `.gd.com`）後，可於多子網域網站間共享同一組 SSO Cookie。
* **模式 C — 後方業務 API 與 Native App（Bearer 模式）**：
  * 後方微服務僅需於 YARP 註冊路由，不需實作 JWE 解密或直連 Redis，統一讀取 `X-User-Info`。
  * Native App 先呼叫 `POST /api/auth/token` 取得 `token` 與 `refreshToken`，之後每次攜帶 `Authorization: Bearer <token>`。
  * 收到 `401 + SSO-003` 時，以 JSON Body `{ "refreshToken": "..." }` 呼叫 `POST /api/auth/refresh`（Bearer 模式免 CSRF）換發後重試；10 秒寬限期內併發重送同一已消耗 Refresh Token 會取得相同新憑證，逾寬限期重放則觸發 Reuse Detection 吊銷整條 `familyId`。

---

## 5. 關鍵時序圖 (Sequence Diagrams)

### 5.1 `SEQ-01`：受保護網站（整頁導覽、3B 無感續期與 `/api/Auth/Me`）

```mermaid
sequenceDiagram
    autonumber
    participant Browser as "Browser / WebView"
    participant SF as "SecurityFilterMiddleware"
    participant GD as "GlobalDefenseMiddleware"
    participant TS as "TokenService / Redis"
    participant YARP as "YARP Reverse Proxy"
    participant Web as "受保護網站 (target-web1 / SSR)"
    participant Auth as "AuthController (/api/Auth/Me)"

    Browser->>SF: "GET /index (Cookie: sso_token 或 sso_refresh_token)"
    SF->>GD: "通過 SQLi / XSS 過濾"
    GD->>TS: "驗證 sso_token"
    alt "Access Token 有效"
        TS-->>GD: "回傳 userJson"
    else "Access 過期或缺失，但持有效 sso_refresh_token（整頁導覽）"
        GD->>TS: "3B 現場無感續期 RefreshTokenAsync"
        TS-->>GD: "簽發新雙憑證 + userJson"
        GD->>GD: "寫入新 Set-Cookie、改寫當次 Request Cookie sso_token"
    else "無有效憑證或續期失敗"
        GD-->>Browser: "302 Redirect -> /Home/SsoLogin?returnUrl=..."
    end

    GD->>GD: "移除 Authorization、剝離 Refresh Cookie、注入 X-User-Info"
    GD->>YARP: "放行並依 Host / Path 匹配路由"
    YARP->>Web: "轉發請求（含 X-User-Info，無 Refresh Cookie）"
    Web-->>Browser: "200 OK 回傳頁面（含安全回應標頭）"

    Browser->>Auth: "GET /api/Auth/Me（同源帶 Cookie）"
    Auth->>TS: "驗證 Access Token 並讀取 userJson"
    TS-->>Auth: "userJson"
    Auth-->>Browser: "200 OK ResponseEntity(code='00-000', body=userJson)"
```

### 5.2 `SEQ-02`：後方業務 API（Bearer / AJAX、`X-User-Info` 注入與 `401 + SSO-003` 續期）

```mermaid
sequenceDiagram
    autonumber
    participant Client as "SPA / Native App"
    participant GD as "GlobalDefenseMiddleware"
    participant Auth as "AuthController (/api/auth/refresh)"
    participant TS as "TokenService / Redis"
    participant YARP as "YARP Reverse Proxy"
    participant Api as "後方業務 API"

    Client->>GD: "GET /api/orders (Authorization: Bearer A1 或同源 Cookie)"
    GD->>GD: "判定為 API / AJAX 請求 (IsApiOrAjaxRequest)"
    GD->>TS: "ValidateTokenAsync(A1)"

    alt "Token 過期 (SSO-003)"
        TS-->>GD: "拋出 GDException(SSO-003)"
        GD-->>Client: "401 Unauthorized + ResponseEntity(code='SSO-003')"
        Client->>Auth: "POST /api/auth/refresh (Body refreshToken 或同源 Cookie)"
        Auth->>TS: "RefreshTokenAsync (GETDEL 輪換 + 10s 寬限期)"
        TS-->>Auth: "回傳新雙憑證 (A2, R2)"
        Auth-->>Client: "200 OK (新 Token 或 Set-Cookie)"
        Client->>GD: "使用新憑證 A2 重試 GET /api/orders"
        GD->>TS: "ValidateTokenAsync(A2)"
    end

    TS-->>GD: "回傳 userJson"
    GD->>GD: "移除 Authorization、剝離 Refresh Cookie、注入 X-User-Info"
    GD->>YARP: "轉發至對應叢集"
    YARP->>Api: "GET /api/orders (含 X-User-Info，無原始 Authorization)"
    Api-->>Client: "200 OK 業務資料"
```

---

## 6. 例外處理、錯誤碼與結構化日誌 (Errors & Observability)

定義位置：[ssoproxy/Core/SsoProxyCode.cs](../../ssoproxy/Core/SsoProxyCode.cs)（繼承 `gd.Core.GDExCode`）。

| Code | 常數名稱 | HTTP Status | 說明 / 觸發條件 |
| :--- | :--- | :--- | :--- |
| `00-000` | `GDExCode.Success` | `200` | 成功 |
| `SSO-001` | `InvalidToken` | `401` | 無效、遭竄改或已於 Redis 撤銷的 Token |
| `SSO-002` | `UnauthorizedPath` | `403` | 未註冊的路徑，請求被拒絕 |
| `SSO-003` | `TokenExpired` | `401` | Access Token 已過期（通知用戶端刷新） |
| `SSO-004` | `CaptchaMismatch` | `400` / 表單提示 | 圖形驗證碼比對錯誤 |
| `SSO-005` | `InvalidCredentials` | `401` / 表單提示 | 帳號或密碼錯誤 |
| `SSO-006` | `RedisConnectionError` | `500` | Redis 連線異常 |
| `SSO-007` | `MissingCredentials` | `400` | 帳號或密碼為空 |
| `SSO-008` | `CaptchaServiceUnavailable` | `503` / 表單提示 | 驗證碼服務暫時無法使用 |
| `99-003` | `GDExCode.Unauthorized` | `401` | 完全缺少憑證 |
| `99-005` | `GDExCode.Forbidden` | `403` | 同源 CSRF 驗證未通過 |
| `99-999` | `GDExCode.UnknownError` | `500` | 未捕捉系統例外 |

**結構化日誌前綴**：`[SSO_BYPASS]`、`[SSO_ROUTE_PUBLIC_BYPASS]`、`[SSO_ROUTE_PATTERN_BYPASS]`、`[SSO_MISSING_TOKEN]`、`[SSO_AUTH_SUCCESS]`、`[SSO_AUTH_FAIL]`、`[SSO_TOKEN_EXPIRED]`、`[SSO_MIDDLEWARE_AUTO_REFRESH]`、`[SSO_REFRESH_SUCCESS]`、`[SSO_REFRESH_FAIL]`、`[SSO_COOKIE_HEAL]`、`[SSO_CSRF_BLOCKED]`、`[SSO_GLOBAL_ERROR]`、`[SSO_API_TOKEN_SUCCESS]`、`[SSO_API_TOKEN_ERROR]`。

---

## 7. Docker Compose 拓撲與 `appsettings.json` 完整組態規格

### 7.1 Docker Compose 服務角色
| Service | 角色 | 備註 |
| :--- | :--- | :--- |
| `sso-poc-nginx` | 對外唯一入口 | Nginx Load Balancer |
| `sso-poc-proxy1` / `sso-poc-proxy2` | Proxy 雙節點 | `healthcheck` / Active-Active |
| `sso-poc-captcha` | 獨立圖形驗證碼服務 | 內部校驗 + 公開產生（限流） |
| `sso-poc-redis-master` | Redis 主節點 | 寫入 Token 狀態 |
| `sso-poc-redis-slave` | Redis 從節點 | 自動同步 |
| `sso-poc-sentinel1` / `sso-poc-sentinel2`（壓測覆寫補齊 `sentinel3`） | Redis Sentinel | 故障轉移監控 |
| `sso-poc-mssql2022` | SQL Server | YARP 動態路由與 DAO 持久化（選配 / 外部連線） |
| `sso-poc-target-web1` / `sso-poc-target-web2` / `etreasury` | 受保護目標網站 | 靜態站與 Nuxt SSR 範例站 |

### 7.2 `appsettings.json` 組態參數說明
對應檔案：[ssoproxy/appsettings.json](../../ssoproxy/appsettings.json)。正式與容器環境可透過環境變數覆寫（以雙底線 `__` 代表冒號 `:`，例如 `Jwe__Secret`、`ConnectionStrings__Redis`）。

> **安全提醒**：任何機密欄位（`Jwe:Secret`、`CaptchaService:ApiKey`、`DataProtection:CertificatePassword`、`ConnectionStrings:Redis`、`ConnectionStrings:MSSQL`）於 `appsettings.json` 皆刻意留空，請一律透過環境變數或 Secret Manager 注入。

#### Logging / AllowedHosts / SsoCookieDomain
| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `Logging:LogLevel:Default` | `string` / `"Information"` | ASP.NET Core 全域預設日誌等級。 |
| `Logging:LogLevel:Microsoft.AspNetCore` | `string` / `"Warning"` | ASP.NET Core 框架內部元件的日誌等級，降低系統雜訊。 |
| `Logging:LogLevel:Yarp` | `string` / `"Information"` | YARP 反向代理模組的日誌等級，便於追蹤路由轉發與代理診斷。 |
| `AllowedHosts` | `string` / `"localhost;127.0.0.1;*.gd.com;..."` | Host Filtering 白名單（分號分隔），防止 Host Header Injection（不可設為 `*`）。 |
| `SsoCookieDomain` | `string` / `""` | SSO Cookie 跨子網域 `Domain` 屬性。留空採 Host-Only；設定如 `.gd.com` 時會一併清除舊 Host-Only Cookie 避免衝突。 |

#### Jwe（雙憑證生命週期）
| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `Jwe:Secret` | `string` / `""`（**必填**） | 簽發與解密 JWE 及加密寬限期快取之主密鑰（HKDF-SHA256 派生）。支援純字串或 `base64:` 前綴，長度**不得少於 32 bytes（256-bit）**；缺失或不足時啟動 Fail-Fast。 |
| `Jwe:KeyId` | `string` / `"v1"` | JWE Protected Header `kid` 識別碼；非空時解密強制比對一致。 |
| `Jwe:TokenExpiryMinutes` | `int` / `30` | Access Token（JWE）與 `sso_token` Cookie 有效期限（分鐘）。 |
| `Jwe:RefreshTokenExpiryMinutes` | `int` / `480` | Refresh Token 固定絕對上限（分鐘，預設 8 小時）；設為 `0` 可緊急停用簽發。 |
| `Jwe:RefreshGraceWindowSeconds` | `int` / `10` | 輪換後併發寬限期（秒）；寬限期內重送回傳相同新憑證，逾寬限期觸發 Reuse Detection 吊銷整條 `familyId`。 |

#### CaptchaService（獨立圖形驗證碼服務）
| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `CaptchaService:PublicGeneratePath` | `string` / `"/captcha/api/v1/challenges"` | 傳遞給登入頁前端的公開驗證碼產生端點路徑。 |
| `CaptchaService:InternalBaseUrl` | `string` / `"http://sso-poc-captcha:8080"` | S2S 內部校驗端點（`/internal/v1/challenges/verify`）基底 URL。 |
| `CaptchaService:AppId` | `string` / `"ssoproxy"` | 呼叫驗證碼服務之來源應用 ID。 |
| `CaptchaService:Scene` | `string` / `"login"` | 圖形驗證碼使用場景識別碼。 |
| `CaptchaService:ApiKey` | `string` / `""`（**啟用驗證碼時必填**） | S2S 內部驗證 API 金鑰；缺失時 Fail-Closed 拒絕登入。 |
| `CaptchaService:TimeoutSeconds` | `int` / `3` | `HttpClient` 逾時秒數（自動限制於 `1`~`30` 秒）；逾時不重試並採 Fail-Closed。 |

#### Security（傳輸安全、Cookie 與安全標頭）
| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `Security:TrustedProxies` | `string[]` / `["172.31.254.10"]` | 受信任反向代理 IP 清單，供 `ForwardedHeadersMiddleware` 採信 `X-Forwarded-For` / `X-Forwarded-Proto`。 |
| `Security:RequireSecureCookie` | `bool?` / `null` | 控制 Cookie `Secure` 旗標；`null` 時依環境自動判定。 |
| `Security:EnableHttpsEnforcement` | `bool?` / `null` | 控制 HSTS 與 HTTPS 重導向；`null` 時於非 Development 環境自動啟用。 |
| `Security:UseHostPrefixCookie` | `bool` / `false` | 符合條件（無 `SsoCookieDomain` 且為 `Secure`）時啟用 `__Host-sso_token` 與 `__Host-sso_refresh_token`。 |
| `Security:Headers:Enabled` | `bool` / `true` | 是否啟用 `SecurityHeadersMiddleware`。 |
| `Security:Headers:XFrameOptions` | `string` / `"DENY"` | 預設禁止 iframe 嵌入（下游已自設則不覆寫）。 |
| `Security:Headers:ReferrerPolicy` | `string` / `"strict-origin-when-cross-origin"` | 控制跨來源 `Referer` 揭露程度。 |
| `Security:Headers:PermissionsPolicy` | `string` / `"geolocation=(), microphone=(), camera=()"` | 預設停用敏感瀏覽器權限。 |
| `Security:Headers:ContentSecurityPolicy` | `string` / `"default-src 'self'; ..."` | 套用於 `ssoproxy` 本機頁面（如 `/Home/SsoLogin`）之 CSP。 |
| `Security:Headers:ProxyContentSecurityPolicy` | `string` / `"frame-ancestors 'none'"` | 套用於 YARP 轉發回應之預設 CSP（下游已自設則不覆寫）。 |

#### DataProtection（金鑰持久化與靜態加密）
| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `DataProtection:KeyDirectory` | `string` / `""` | 金鑰環存放目錄；留空自動退回 `/app/dp-keys` 或執行目錄 `dp-keys`。多節點須共享磁碟區。 |
| `DataProtection:CertificatePath` | `string` / `""` | 選填 PKCS#12（`.pfx`）憑證路徑，用於靜態加密金鑰環。 |
| `DataProtection:CertificatePassword` | `string` / `""` | 解鎖上述憑證所需密碼（須由環境變數注入）。 |

#### BypassIP / ConnectionStrings / SsoWhitelist / ReverseProxyCache
| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `BypassIP` | `string` / `"127.0.0.1,172.31.254.8"` | 免驗證 IP 白名單（逗號分隔精確比對），用於 `GlobalDefenseMiddleware` 與 `MgrController`。 |
| `ConnectionStrings:Redis` | `string` / `""`（**必填**） | Redis / Redis Sentinel 連線字串。 |
| `ConnectionStrings:MSSQL` | `string` / `""`（**必填**） | SQL Server 資料庫連線字串。 |
| `SsoWhitelist` | `string[]` / `["^/*/health$", ...]` | 全域靜態免驗證路徑 Regex 清單（不分大小寫）；單站動態設定改由 `ssoproxymgr` 管理。 |
| `ReverseProxyCache:RedisKey` | `string` / `"ssoproxy:reverseproxy:config"` | YARP 路由快照 Redis 鍵名。 |
| `ReverseProxyCache:ExpiryMinutes` | `int` / `1440` | YARP 快取存活時間（分鐘）；`<= 0` 不設過期。 |
