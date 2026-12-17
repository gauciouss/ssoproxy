# SSO Proxy 系統設計文件

## 專案名稱：Webview 邊緣防禦與單一登入代理系統 (SSO Proxy)

---

## 1. 系統概述

本系統旨在提供一套非侵入式的邊緣防禦代理，將登入驗證、Token 管理、請求篩選與路由轉發集中在 Proxy 層，讓目標網站（Target Web）不必自行處理登入與身分驗證邏輯。

目前實作以 ASP.NET Core MVC + YARP Reverse Proxy 為核心，部署於 Docker Compose 多容器環境中，並搭配 Redis Sentinel 形成高可用快取層。該 Proxy 同時接管查詢、Header、Cookie、Form 的安全檢查，並在入口層統一攔截 SQL Injection、XSS 與其他可疑請求 payload。

### 核心設計哲學
- 強大邊緣，後端放手：安全防禦與驗證邏輯集中在 Proxy，目標應用保留純粹的業務邏輯。
- 無狀態化：Proxy 節點可水平擴展，雙活部署簡化擴容與故障轉移。
- 入口安全：透過 `SecurityFilterMiddleware` 先驗證請求，避免危險輸入進入 Controller / DAO / YARP。
- 風險隔離：Token 驗證、路徑白名單、Global Defense 與 reverse proxy 分層處理，降低攻擊面。

---

## 2. 系統架構

### 2.1 目前部署拓撲

```mermaid
flowchart LR
    Client[瀏覽器 / WebView / App]
    LB[Nginx Load Balancer<br/>外部 80]
    P1[ssoproxy-1]
    P2[ssoproxy-2]
    S1[Redis Sentinel 1]
    S2[Redis Sentinel 2]
    RM[Redis Master]
    RR[Redis Replica]
    W1[target-web1]
    W2[target-web2]
    MSSQL[SQL Server]

    Client --> LB
    LB --> P1
    LB --> P2
    P1 --> S1
    P1 --> S2
    P2 --> S1
    P2 --> S2
    S1 --> RM
    S2 --> RM
    RM -. replication .-> RR
    P1 --> W1
    P1 --> W2
    P2 --> W1
    P2 --> W2
    P1 --> MSSQL
    P2 --> MSSQL
```

### 2.2 請求處理流程

```text
UseStaticFiles
    -> SecurityFilterMiddleware
        -> GlobalDefenseMiddleware
            -> MVC Controller / API
            -> YARP Reverse Proxy
```

請求在進入業務邏輯之前，會先執行 `SecurityFilterMiddleware`，檢查下列來源：

- `Path`
- `QueryString`
- `Header`
- `Cookie`
- `Form`

檢查內容包含：

- SQL Injection payload
- XSS payload
- 不合法控制字元
- 明顯的 `OR 1=1`、`UNION SELECT`、`<script>`、`javascript:` 等惡意內容

若偵測到可疑輸入，Proxy 直接回覆 `400 Bad Request`，不再讓請求進入後續流程。

---

## 3. 技術選型與模組責任

### 3.1 技術堆疊
- 開發框架：ASP.NET Core MVC on .NET 10
- 反向代理：YARP
- 快取與 HA：Redis 7.2 + Redis Sentinel
- 資料庫：SQL Server 2022（PoC / 資料持久化預留）
- 容器基底：Alpine Linux / dotnet:10.0-alpine
- 測試框架：xUnit

### 3.2 主要元件

| 元件 | 實作位置 | 責任 |
| --- | --- | --- |
| Web Host / Pipeline | [ssoproxy/Program.cs](Program.cs) | 註冊 MVC、YARP、Redis、Service、全域 Middleware |
| 安全過濾器 | [ssoproxy/Middleware/SecurityFilterMiddleware.cs](Middleware/SecurityFilterMiddleware.cs) | 入口層掃描 Query、Header、Cookie、Form、Path，攔截 SQL Injection / XSS |
| 全域防禦 | [ssoproxy/Middleware/GlobalDefenseMiddleware.cs](Middleware/GlobalDefenseMiddleware.cs) | Token 驗證、路徑白名單、路由層級驗證策略放行（`require_token` / `bypass_path_patterns`）、授權導向登入頁 |
| 路徑驗證 | [ssoproxy/Services/PathValidatorService.cs](Services/PathValidatorService.cs) | 處理登入與受保護路徑白名單 |
| 路由驗證策略 | [ssoproxy/Services/Auth/RouteAuthPolicyService.cs](Services/Auth/RouteAuthPolicyService.cs) | 依命中之 YARP Route Metadata 評估 `require_token` 與 `bypass_path_patterns`（Regex，含 100ms 逾時保護與 Fail-Closed 預設全保護），並提供儲存／發佈前 Regex 語法檢核 |
| 登入服務 | [ssoproxy/Services/Auth/LoginService.cs](Services/Auth/LoginService.cs) | 驗證帳密、產生登入結果與 Token |
| Token 服務 | [ssoproxy/Services/Auth/TokenService.cs](Services/Auth/TokenService.cs) | Token 建立、讀取與刪除 |
| DAO 範本 | [ssoproxy/Repository/DaoTemplate.cs](Repository/DaoTemplate.cs) | 依資料庫抽象方式包裝參數與 SQL 執行 |
| SQL 防護 | [ssoproxy/Repository/SqlInjectionGuard.cs](Repository/SqlInjectionGuard.cs) | SQL Injection 檢測與安全參數清理 |
| YARP 代理 | [ReverseProxyConfigService.cs](Services/Proxy/ReverseProxyConfigService.cs) / [DynamicProxyConfigProvider.cs](Proxy/DynamicProxyConfigProvider.cs) | 啟動時由 SQL Server 載入路由／叢集／目的地（並以 Redis 快取備援），支援經由 `/api/Mgr/publish` 熱更新動態轉發至受保護網站與後方 API |

---

## 4. 安全設計

### 4.1 SecurityFilterMiddleware

`SecurityFilterMiddleware` 是目前的統一入口安全屏障，目的在於把橫跨多個 API / MVC / 路由的危險請求集中處理，避免安全檢查散落在 DAO、Controller 或未統一邏輯中。

它目前會處理以下項目：

1. `Path` 檢查
   - 例如 `/health`、`/login`、`/api/*` 等路徑，如果帶有惡意字串，直接拒絕。

2. `QueryString` 檢查
   - 檢查 `?q=...`、`?redirect=...` 等引數是否包含 SQL 或 XSS 攻擊語法。

3. `Header` 檢查
   - 會檢查 `Accept`、`User-Agent`、`Authorization` 等 Header 值。
   - 這裡特別避免將正常 HTTP Header 值（如 `text/html, */*`）誤判為 SQL 注入。

4. `Cookie` 檢查
   - 檢查登入 Cookie 或其他可疑 cookie 是否帶有惡意 payload。

5. `Form` 檢查
   - 包含登入表單、提交內容、JSON-form payload 等表單內容一併檢查。

### 4.2 SQL Injection 保護

`SqlInjectionGuard` 會檢查：

- `OR 1=1`
- `UNION SELECT`
- `DROP TABLE`
- `DELETE FROM`
- `WAITFOR`、`DECLARE`、`EXEC`
- 惡意註解 `--`、`/* */`
- 邊界條件與控制字元

並在 DAO / parameterized query 使用前做安全清理，降低直接注入資料庫的風險。

### 4.3 XSS 保護

XSS 檢查目前也已整合進 `SqlInjectionGuard.IsRequestValueSuspicious`，會檢查：

- `<script>`
- `<img onerror>`
- `javascript:`
- `vbscript:`
- `onload=` 等事件型攻擊向量

這使 Proxy 不會將這些惡意內容放進後續處理流程。

---

## 5. 與受保護網站及後端 API 的互動機制

`ssoproxy` 採「強大邊緣、後端放手」的架構設計，在網路邊界統一接管安全過濾、SSO 身分驗證、憑證續期與路由分發，讓下游客戶端／網站（靜態網站、SPA、SSR）與後方業務 API 無須各自重複實作登入與 JWE 驗簽邏輯。

### 5.1 整體流量管線與動態路由分派

依據 [Program.cs](Program.cs) 的管線註冊順序，所有經由上游負載平衡器（例如 Nginx / F5）進入 `ssoproxy` 的 HTTP 請求會依下列順序通過處理鏈：

```text
UseForwardedHeaders (還原 X-Forwarded-For / X-Forwarded-Proto)
    -> SecurityHeadersMiddleware (回應階段移除伺服器指紋並補齊安全標頭)
        -> [選用] UseHsts / UseHttpsRedirection
            -> UseStaticFiles (ssoproxy 本機 wwwroot 靜態資源)
                -> UseRouting
                    -> SecurityFilterMiddleware (全域 SQL Injection / XSS 掃描)
                        -> GlobalDefenseMiddleware (白名單放行、Token 驗證、分流與標頭改寫)
                            -> MapControllerRoute / API Controllers (本機端點優先)
                            -> MapReverseProxy (YARP 依路由規則轉發至受保護網站或後方 API)
                            -> MapHealthChecks("/health")
```

#### 路由優先權與動態轉發來源
1. **本機端點優先處理**：登入／登出頁面（`/Home/*`、`/Login/SubmitSsoLogin`、`/Logout`）、驗證與使用者資訊 API（`/api/Auth/*`、`/api/Token`）、管理熱更新端點（`/api/Mgr/*`）、健康檢查（`/health`）及 `ssoproxy` 自身 `wwwroot` 靜態檔，皆於本機直接回應，不會被 YARP 轉發至下游。
2. **YARP 動態路由分派**：未命中本機 Controller 的請求（包含受保護網站頁面與掛載於同一入口下的後方業務 API），通過安全與認證檢查後進入 `MapReverseProxy()`。
3. **組態載入與熱更新**：YARP 路由不由靜態 `appsettings.json` 寫死，而是透過 [ReverseProxyConfigService.cs](Services/Proxy/ReverseProxyConfigService.cs) 與 [DynamicProxyConfigProvider.cs](Proxy/DynamicProxyConfigProvider.cs) 於啟動時自 SQL Server 資料表（`dbo.proxy_route` 的 `match_hosts`、`match_path`、`route_order`、`require_token`、`bypass_path_patterns` 與 `dbo.proxy_destination`）載入，由 `ReverseProxySqlConfigLoader` 將 `RequireToken`（預設 `true` 全保護）與 `BypassPathPatterns`（每行一筆 Regex）寫入 YARP `RouteConfig.Metadata` 並同步寫入 Redis 快取（`ReverseProxyCache:RedisKey`，預設 `ssoproxy:reverseproxy:config`）作為 DB 不可用時的備援；營運期間可透過管理後台呼叫 `POST /api/Mgr/publish`（含發佈前 Regex 語法檢核）熱更新記憶體中的 YARP 路由與目標節點。既有資料庫可執行 [schema.sql](../database-config/schema.sql) 內的 Idempotent 升級語句完成欄位補齊。

---

### 5.2 放行規則與請求分流（受保護網站 vs. 後方 API）

#### 1. 免驗證放行條件
在 `GlobalDefenseMiddleware` 中，符合下列任一條件的請求會直接放行至下游或本機端點（記錄 `[SSO_BYPASS]`、路由策略放行或 IP 放行日誌）：
- **登入與認證綠色通道（[PathValidatorService.cs](Services/PathValidatorService.cs)）**：`/Home/SsoLogin`、`/Home/Error`、`/Home/SubmitSsoLogin`、`/Login/SubmitSsoLogin`、`/Logout`、`/api/Token`、`/api/auth`、`/api/auth/token`、`/api/auth/refresh`、`/api/auth/logout`、`/api/auth/me`（含尾端斜線變體）。其中 `/api/auth/me` 由 `AuthController.Me()` 直接驗證 Cookie 或 `Authorization: Bearer`，避免 Middleware 提早移除 `Authorization` Header。
- **靜態資源前綴**：`/css/`、`/js/`、`/lib/` 開頭的路徑。
- **`SsoWhitelist` 正規表示式白名單**：於 `appsettings.json` 定義（例如 `^/*/health$`、`^/*/public/.*$`、常見圖片／樣式／腳本副檔名）。
- **`BypassIP` 來源白名單**：經 `BypassIpFilter.IsIpAllowed` 與用戶端 IP 精確比對符合時直接放行。
- **路由層級驗證策略放行（[RouteAuthPolicyService.cs](Services/Auth/RouteAuthPolicyService.cs)）**：因 `UseRouting()` 位於 `GlobalDefenseMiddleware` 之前，Middleware 可透過 `context.GetEndpoint()` 取得本次請求命中的 YARP Route Metadata（未命中 Route、Metadata 缺失、Regex 異常或逾時皆採 **Fail-Closed 預設全保護**）：
  - **整條路由／網域免驗證（`require_token = false`）**：後台 `ssoproxymgr` 的 Routes 表格提供「需驗證 Token」Checkbox（預設 `true`）；取消勾選後，無需 Token 即可進入該 Domain 頁面（記錄 `[SSO_ROUTE_PUBLIC_BYPASS]`）。若使用者已持有有效 Token，仍可呼叫 `/api/auth/Me` 取得登入資訊。
  - **受保護網站特定路徑免驗證（`require_token = true` + `bypass_path_patterns`）**：維持整站保護下，針對該路由設定多行 Regex 樣式（以換行分隔、不分大小寫、單次比對逾時 100ms 防 ReDoS）；符合任一規則即免驗證放行（記錄 `[SSO_ROUTE_PATTERN_BYPASS]`），未命中則照常強制驗證 Token。
  - **安全清理**：經路由策略免驗證放行前，一律清除外部可能偽造的 `X-User-Info` 標頭，並剝離 `sso_refresh_token` / `__Host-sso_refresh_token` Cookie（BR-09）。

#### 2. 憑證讀取順序
未命中放行條件的受保護請求，`GlobalDefenseMiddleware` 會依下列順序萃取憑證：
1. **Access Token 來源**：優先讀取 `Authorization: Bearer <token>` 標頭；若請求未帶 `Authorization` 標頭，則改讀 Cookie（優先 `__Host-sso_token`，其次 `sso_token`）。
2. **Refresh Token 來源**：僅於未帶 `Authorization` 標頭（即 Cookie 模式）時，同步檢查 `__Host-sso_refresh_token` 或 `sso_refresh_token` Cookie，以備整頁瀏覽器無感續期使用。

#### 3. 請求分流判定（`GlobalDefenseMiddleware.IsApiOrAjaxRequest`）
為同時兼顧傳統瀏覽器整頁體驗與前端 AJAX / SPA / Native App 的精細錯誤處理，只要請求符合以下**任一**條件，即歸類為 **API / AJAX 請求**，否則歸類為**受保護網站瀏覽器整頁導覽**：
- 請求帶有 `Authorization` 標頭；
- 請求路徑以 `/api` 開頭（不分大小寫）；
- HTTP Method 非 `GET`（如 `POST`、`PUT`、`DELETE` 等）；
- 帶有 `X-Requested-With` 標頭；
- `Sec-Fetch-Mode` 標頭為 `cors` 或 `fetch`；
- `Accept` 標頭為空，或內容未包含 `text/html`。

#### 4. 不同驗證結果下的差異化處置

| 驗證情境 | 受保護網站（瀏覽器整頁導覽） | 後方業務 API / AJAX / Native App |
| :--- | :--- | :--- |
| **驗證成功** | 執行標頭／Cookie 改寫後轉發至受保護網站 | 執行標頭／Cookie 改寫後轉發至後方 API |
| **完全缺少 Access 與 Refresh 憑證** | `302 Redirect` 至 `/Home/SsoLogin?returnUrl=<原路徑與查詢參數>`（`[SSO_MISSING_TOKEN]`） | `401 Unauthorized` + JSON `ResponseEntity`（`header.code = "99-003"`，並加上 `Cache-Control: no-store`） |
| **Access Token 無效、遭竄改或已於 Redis 撤銷** | `302 Redirect` 至 `/Home/SsoLogin?returnUrl=...`（`[SSO_AUTH_FAIL]`） | `401 Unauthorized` + JSON `ResponseEntity`（`header.code = "SSO-001"`） |
| **Access Token 已過期（`SSO-003`），或缺少 Access Cookie 但持有 Refresh Cookie** | **觸發子模式 3B 現場無感續期**：<br/>直接呼叫 `TokenService.RefreshTokenAsync` 換發新雙憑證；成功則透過 `Set-Cookie` 寫入新 `sso_token` 與 `sso_refresh_token`、`Cache-Control: no-store`，同步更新當次請求標頭與 Cookie 後直接放行下游。<br/>若續期失敗（如逾 8 小時絕對上限或觸發重放偵測），則清除雙 Cookie 並 `302 Redirect` 至 `/Home/SsoLogin?returnUrl=...`。 | 不執行自動續期，直接回傳 `401 Unauthorized` + JSON `ResponseEntity`（`header.code = "SSO-003"`、`Cache-Control: no-store`）。<br/>由前端 SPA 或 App 接收 `SSO-003` 後，主動呼叫 `POST /api/auth/refresh` 完成換發再重試原 API。 |

---

### 5.3 轉發下游時的標頭與 Cookie 改寫契約（憑證隔離與身分注入）

當受保護請求驗證通過（或完成 3B 現場續期）並準備交由 YARP 轉發至受保護網站或後方 API 時，`ssoproxy` 會執行嚴格的憑證隔離與身分注入（此外，經由路由策略 `require_token = false` 或命中 `bypass_path_patterns` 免驗證放行的請求，亦會強制移除外部傳入的 `X-User-Info` 並剝離 Refresh Token Cookie）：

| 方向 | 對象 Header / Cookie | Proxy 處置行為 | 設計目的與下游影響 |
| :--- | :--- | :--- | :--- |
| **轉發至下游（Request）** | `X-User-Info` | **新增／覆寫**為 Redis 中該 Token 對應的使用者 JSON（例如 `ID`、`Accounts` 等欄位） | 下游網站後端或業務 API 可直接解析 `X-User-Info` 辨識使用者身分，無需具備 JWE 金鑰或直連 Redis。 |
| **轉發至下游（Request）** | `Authorization` | **一律移除** | 防止原始 JWE Access Token 洩漏至下游應用程式記錄或第三方服務。 |
| **轉發至下游（Request）** | `sso_refresh_token` / `__Host-sso_refresh_token`（Cookie） | **自 `Cookie` Header 中完全剝離（BR-09）** | 確保長效 Refresh Token 僅存於瀏覽器與 `ssoproxy` 邊界，任何下游網站或 SSR 伺服器皆無法接觸。 |
| **轉發至下游（Request）** | `sso_token` / `__Host-sso_token`（Cookie） | **保留並維持有效值**：<br/>1. 若偵測到同名 `sso_token` 並存（歷史 Host-Only Cookie 與 `SsoCookieDomain` 共存），僅保留通過驗證的 Token 並對瀏覽器下發刪除舊 Host-Only Cookie 指令（`[SSO_COOKIE_HEAL]`）。<br/>2. 3B 現場續期成功時，將當次請求 `Cookie` Header 的 Access Token 同步改寫為新簽發值。 | 讓 Nuxt SSR 等下游伺服器在「同一筆請求」即可讀到正確且最新的 `sso_token`，不會因殘留或剛過期的 Cookie 而向 `/api/auth/Me` 查詢失敗。 |
| **回傳給用戶端（Response）** | 安全回應標頭（[SecurityHeadersMiddleware.cs](Middleware/SecurityHeadersMiddleware.cs)） | 1. 一律移除 `Server`、`X-Powered-By`。<br/>2. 強制設定 `X-Content-Type-Options: nosniff`。<br/>3. 僅在下游回應**未自行設定**時補上 `X-Frame-Options`（預設 `DENY`）、`Referrer-Policy`、`Permissions-Policy` 與 `ProxyContentSecurityPolicy`（預設 `frame-ancestors 'none'`）。 | 消除伺服器指紋並防範 Clickjacking / MIME Sniffing，同時不覆寫下游網站自訂的 `Content-Security-Policy`。 |

---

### 5.4 受保護網站與後方 API 的常見整合模式與時序圖

#### 模式 A — 靜態網站 / SPA 前端（以 `target-web1` 為例）
- 由於 `sso_token` 與 `sso_refresh_token` 均為 `HttpOnly` Cookie，瀏覽器端 JavaScript 無法直接讀取或解析 JWE。
- 受保護網站前端載入後，以同源請求 `GET /api/Auth/Me`（`credentials: "same-origin"`）透過 `ssoproxy` 查詢目前登入者資訊。
- 若 API 或 `/api/Auth/Me` 回傳 `401` 且 `header.code === "SSO-003"`，前端可發起同源 `POST /api/auth/refresh`（不帶 JSON Body 的 Cookie 模式，受 `CookieCsrfValidator` 同源 Origin/Referer 驗證保護）；`ssoproxy` 驗證同源與 Refresh Cookie 後會透過 `Set-Cookie` 更新雙憑證（回應 Body 僅含到期時間，不暴露明文 `refreshToken`），前端即可無縫重試原請求。
- 登出時呼叫 `POST /api/Auth/logout`（同源 Cookie 模式），撤銷該筆工作階段所屬整條 `familyId` 並清除雙 Cookie，再導向 `/Home/SsoLogin`。

#### 模式 B — SSR 網站（以 Nuxt 3 `target-web3` 為例）
- 使用者在瀏覽器整頁導覽受保護 SSR 頁面時，即使 Access Cookie 已過期或被瀏覽器清除，`GlobalDefenseMiddleware` 會於轉發前自動完成 **3B 現場無感續期**，同步下發新 `Set-Cookie` 並將當次轉發請求的 `X-User-Info` 與 `Cookie` Header 更新為新憑證。
- SSR 伺服器端可直接信任來自內網 `ssoproxy` 的 `X-User-Info` Header，或於 SSR 階段轉帶該次請求的 `Cookie` 呼叫 `GET /api/auth/Me` 取得登入資料（`target-web3` 並搭配同源 `/api/session/check` 輔助判斷 `HttpOnly` Cookie 存在性）。
- 當 `SsoCookieDomain` 設定為共用父網域（例如 `.gd.com`）時，使用者於單一子網域登入後，切換至其他受保護子網域網站可沿用同一組 SSO Cookie。

#### 模式 C — 後方業務 API 與 Native App（Bearer 模式）
- 後方微服務或業務 API 只需於 YARP 註冊路由，不需實作 JWE 解密或連入 Redis，即可受到 `SecurityFilterMiddleware`（SQLi / XSS 攔截）與 `GlobalDefenseMiddleware`（Token 驗證）保護；業務端僅需讀取請求中的 `X-User-Info` Header 即可取得身分。
- Native App 或無 Cookie 用戶端先呼叫 `POST /api/auth/token`（或 `/api/Token`）取得 `token` 與 `refreshToken`，之後每次呼叫後方業務 API 均攜帶 `Authorization: Bearer <token>`。
- 當業務 API 請求因 Access Token 過期被 `ssoproxy` 攔截並回傳 `401` + `SSO-003` 時，App 改以 JSON Body `{ "refreshToken": "..." }` 呼叫 `POST /api/auth/refresh`（Bearer 模式免 CSRF 檢查）換取新雙憑證後重試；若併發請求於 10 秒寬限期（`Jwe:RefreshGraceWindowSeconds`）內重送同一已消耗 Refresh Token，會取得加密快取的同一組新憑證，逾寬限期重放則觸發 Reuse Detection 立即吊銷整條 `familyId` 登入鏈。

#### 時序圖一：受保護網站（整頁導覽、3B 無感續期與 `/api/Auth/Me`）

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

#### 時序圖二：後方業務 API（Bearer / AJAX 請求轉發、`X-User-Info` 注入與 `401 + SSO-003` 續期）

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

### 5.5 下游系統對接檢核要點

- **網路邊界隔離（防止 Header 偽造）**：下游受保護網站與後方業務 API 應僅允許來自 `ssoproxy`（Docker 內網或受控網段）的流量，不可直接對外暴露並信任來路不明的 `X-User-Info` 標頭。
- **勿依賴已隔離的憑證**：下游系統不會收到 `Authorization` Header（已被移除）與 `sso_refresh_token` / `__Host-sso_refresh_token` Cookie（已被剝離），身分識別請統一讀取 `X-User-Info` 或由前端同源呼叫 `/api/Auth/Me`。
- **同源 CSRF 限制**：瀏覽器端以 Cookie 模式呼叫 `POST /api/auth/refresh` 或 `POST /api/Auth/logout` 時，須確保來源 `Origin` / `Referer` 與目前請求 `Host` 同源（或於 `Security:AllowedCsrfOrigins` 顯式允許），且 `Sec-Fetch-Site` 不得為 `cross-site`，否則將回傳 `403 Forbidden`。
- **免驗證與白名單路徑無身分注入**：命中 `PathValidatorService` 綠色通道、`SsoWhitelist`，或經路由策略（`require_token = false` 與 `bypass_path_patterns`）放行的公開路徑會跳過 Token 驗證，因此**不會**注入 `X-User-Info`（且路由策略放行時會主動清除外部傳入的 `X-User-Info`），下游公開端點不應假設該標頭必然存在；前端若需於公開頁面辨識已登入使用者，可同源呼叫 `GET /api/auth/Me`。

---

## 6. 啟動與執行

```bash
docker compose up -d --build
docker compose ps
docker compose logs -f sso-poc-proxy1
```

對外網路入口為 `http://localhost`，內部由 Nginx 分流至雙 Proxy。

### 6.1 Host-based 路由設定

若要使用 Host-based YARP 路由，需在本機 host 檔加入：

```text
127.0.0.1 test1.gd.com test2.gd.com
```

### 6.2 登入與測試範例

```bash
curl -X POST http://test1.gd.com/api/Token \
  -H 'Content-Type: application/json' \
  -d '{"username":"admin","password":"admin123"}'
```

登入後可測試：

```bash
curl -H 'Host: test1.gd.com' --cookie 'sso_token=<token>' http://127.0.0.1/targetpage.html
curl -H 'Host: test2.gd.com' --cookie 'sso_token=<token>' http://127.0.0.1/index.html
```

---

## 7. Docker Compose 設定

### 7.1 服務角色

| Service | 角色 | 備註 |
| --- | --- | --- |
| `sso-poc-nginx` | 對外唯一入口 | Nginx Load Balancer |
| `sso-poc-proxy1` / `sso-poc-proxy2` | Proxy 雙節點 | healthcheck / active-active |
| `sso-poc-redis-master` | Redis 主節點 | 寫入 Token 狀態 |
| `sso-poc-redis-slave` | Redis 從節點 | 自動同步 |
| `sso-poc-sentinel1` / `sso-poc-sentinel2` | Redis Sentinel | 故障轉移監控 |
| `sso-poc-mssql2022` | SQL Server | 資料持久化/DAO 預留 |
| `sso-poc-target-web1` / `sso-poc-target-web2` | 受保護網站 | 模擬 target web |

---

## 8. `appsettings.json` 組態參數說明

本節記錄 [appsettings.json](appsettings.json) 中所有設定項的用途、預設值與實作行為。正式與容器部署環境可透過環境變數覆寫任意階層參數（ASP.NET Core 以雙底線 `__` 代表冒號 `:`，例如 `Jwe__Secret`、`ConnectionStrings__Redis`）。

> **安全提醒：** 任何機密欄位（`Jwe:Secret`、`CaptchaService:ApiKey`、`DataProtection:CertificatePassword`、`ConnectionStrings:Redis`、`ConnectionStrings:MSSQL`）於 `appsettings.json` 皆刻意留空，請一律透過環境變數或 Secret Manager 注入，切勿明文提交至版本控制。

### 8.1 日誌與主機設定（`Logging` / `AllowedHosts` / `SsoCookieDomain`）

| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `Logging:LogLevel:Default` | `string` / `"Information"` | ASP.NET Core 全域預設日誌等級。 |
| `Logging:LogLevel:Microsoft.AspNetCore` | `string` / `"Warning"` | ASP.NET Core 框架內部元件的日誌等級，降低系統雜訊。 |
| `Logging:LogLevel:Yarp` | `string` / `"Information"` | YARP 反向代理模組的日誌等級，便於追蹤路由轉發與代理診斷。 |
| `AllowedHosts` | `string` / `"localhost;127.0.0.1;*.gd.com;..."` | ASP.NET Core Host Filtering 白名單（分號分隔），僅放行符合清單的 `Host` 標頭，防止 Host Header Injection（不可設為 `*`）。 |
| `SsoCookieDomain` | `string` / `""` | SSO Cookie（`sso_token` 與 `sso_refresh_token`）的跨子網域 `Domain` 屬性。留空時採預設最小範圍 **Host-Only Cookie**；若設定如 `.gd.com`（須至少含一個有效父網域且與目前請求主機相符），寫入時會一併清除舊 Host-Only Cookie，避免同名 Cookie 衝突。 |

### 8.2 JWE 與雙憑證設定（`Jwe`）

由 `TokenService` 讀取，負責 Access Token（JWE `dir` + `A256GCM`）與 Refresh Token 生命週期管理。

| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `Jwe:Secret` | `string` / `""`（**必填**） | 簽發與解密 JWE 及加密寬限期快取的主密鑰材料（經 HKDF-SHA256 分別派生 JWE 金鑰與 Refresh 寬限期金鑰）。支援純字串或 `base64:` 前綴，解碼後長度**不得少於 32 bytes（256-bit）**；缺失或不足時於啟動階段 Fail-Fast 拋出例外。 |
| `Jwe:KeyId` | `string` / `"v1"` | 寫入 JWE Protected Header 的 `kid` 識別碼；解密驗證時若此值非空，會強制比對 `kid` 完全一致，用於密鑰版本控管。 |
| `Jwe:TokenExpiryMinutes` | `int` / `30` | Access Token（JWE）與 `sso_token` Cookie 的有效期限（分鐘）。 |
| `Jwe:RefreshTokenExpiryMinutes` | `int` / `480` | Refresh Token（及 `sso_refresh_token` Cookie）的**純固定絕對上限**（分鐘，預設 8 小時）。每次輪換皆繼承初次登入的絕對截止時間；若設為 `0` 則緊急停用 Refresh Token 簽發（僅發放 Access Token）。 |
| `Jwe:RefreshGraceWindowSeconds` | `int` / `10` | Refresh Token 輪換後的併發寬限期（秒）。寬限期內重送同一把已消耗 Refresh Token 會回傳加密快取的同一組新憑證；逾寬限期重送則觸發 **Reuse Detection** 吊銷整條 `familyId` 登入鏈。此外，主動提前刷新時亦會將舊 Access Token 的 Redis TTL 縮短至此寬限期。 |

### 8.3 獨立圖形驗證碼服務（`CaptchaService`）

由 `HomeController`、`CaptchaServiceProxy` 與 `Program.cs`（Typed `HttpClient`）讀取。

| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `CaptchaService:PublicGeneratePath` | `string` / `"/captcha/api/v1/challenges"` | 傳遞給登入頁前端（`SsoLogin.cshtml`）的公開驗證碼產生端點路徑，由瀏覽器直接呼叫取得新驗證碼圖片。 |
| `CaptchaService:InternalBaseUrl` | `string` / `"http://sso-poc-captcha:8080"` | 後端伺服器對伺服器（S2S）呼叫獨立驗證碼服務內部校驗端點（`/internal/v1/challenges/verify`）的基底 URL。 |
| `CaptchaService:AppId` | `string` / `"ssoproxy"` | 呼叫圖形驗證碼服務時識別來源應用的應用程式 ID。 |
| `CaptchaService:Scene` | `string` / `"login"` | 圖形驗證碼的使用場景識別碼（供驗證碼服務隔離不同流程的挑戰題）。 |
| `CaptchaService:ApiKey` | `string` / `""`（**啟用驗證碼時必填**） | S2S 呼叫內部驗證端點所需的 API 金鑰；缺失時採 Fail-Closed 策略拒絕登入並拋出 `CaptchaServiceUnavailable`。 |
| `CaptchaService:TimeoutSeconds` | `int` / `3` | 呼叫驗證碼服務的 `HttpClient` 逾時秒數（程式內自動限制於 `1` ~ `30` 秒之間）；逾時不重試並採 Fail-Closed。 |

### 8.4 傳輸安全、Cookie 與安全標頭（`Security`）

由 `Program.cs`、`SsoCookieHelper` 與 `SecurityHeadersMiddleware` 讀取。

| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `Security:TrustedProxies` | `string[]` / `["172.31.254.10"]` | 受信任反向代理（例如 F5 BIG-IP / Nginx）的 IP 清單，交由 `ForwardedHeadersMiddleware` 使用，僅信任清單內代理轉傳的 `X-Forwarded-For` 與 `X-Forwarded-Proto`。 |
| `Security:RequireSecureCookie` | `bool?` / `null` | 控制 SSO 與 Antiforgery Cookie 是否強制加上 `Secure` 旗標。`true` 一律啟用、`false` 允許 HTTP 測試；`null` 時依環境自動判定（正式環境或 `Request.IsHttps` 為 `true` 時啟用）。 |
| `Security:EnableHttpsEnforcement` | `bool?` / `null` | 控制是否啟用 HSTS 與 HTTPS 強制重導向（`UseHsts` + `UseHttpsRedirection`）。`null` 時於非 Development 環境自動啟用。 |
| `Security:UseHostPrefixCookie` | `bool` / `false` | 設為 `true` 且符合條件（未設定 `SsoCookieDomain` 且為 `Secure` Cookie）時，將 Cookie 名稱改為 `__Host-sso_token` 與 `__Host-sso_refresh_token`，強化防子網域覆寫保護。 |
| `Security:Headers:Enabled` | `bool` / `true` | 是否啟用 `SecurityHeadersMiddleware`（移除 `Server` / `X-Powered-By` 並補齊安全回應標頭）。 |
| `Security:Headers:XFrameOptions` | `string` / `"DENY"` | `X-Frame-Options` 回應標頭值（預設禁止被任何頁面以 iframe 嵌入，防範 Clickjacking；若下游已自設則不覆寫）。 |
| `Security:Headers:ReferrerPolicy` | `string` / `"strict-origin-when-cross-origin"` | `Referrer-Policy` 回應標頭值，控制跨來源請求時 `Referer` 資訊揭露程度。 |
| `Security:Headers:PermissionsPolicy` | `string` / `"geolocation=(), microphone=(), camera=()"` | `Permissions-Policy` 回應標頭值，預設停用地理位置、麥克風與攝影機等瀏覽器敏感權限。 |
| `Security:Headers:ContentSecurityPolicy` | `string` / `"default-src 'self'; ..."` | 套用於 `ssoproxy` 本機頁面（例如 `/Home/SsoLogin`）的 `Content-Security-Policy` 標頭，禁止 inline script 並限制資源來源。 |
| `Security:Headers:ProxyContentSecurityPolicy` | `string` / `"frame-ancestors 'none'"` | 套用於 YARP 轉發至下游網站請求的預設 CSP（僅在下游回應未自設 CSP 時補上，避免誤擋下游前端腳本）。 |

### 8.5 Data Protection 金鑰持久化與加密（`DataProtection`）

由 `Program.cs` 讀取，用於跨 Active-Active 節點共享 ASP.NET Core Antiforgery Token 等 Data Protection 金鑰。

| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `DataProtection:KeyDirectory` | `string` / `""` | Data Protection 金鑰環（Key Ring）存放目錄路徑。留空時依序自動退回 `/app/dp-keys`（若存在）或執行目錄下的 `dp-keys`。多節點部署須掛載共享磁碟區。 |
| `DataProtection:CertificatePath` | `string` / `""` | 選填之 PKCS#12（`.pfx`）憑證檔案路徑；提供時將以該憑證對存放於檔案系統的 Data Protection 金鑰進行靜態加密。 |
| `DataProtection:CertificatePassword` | `string` / `""` | 解鎖上述 `CertificatePath` 憑證檔案所需的密碼（請透過環境變數或密鑰管理注入）。 |

### 8.6 存取放行、連線字串與反向代理快取（`BypassIP` / `ConnectionStrings` / `SsoWhitelist` / `ReverseProxyCache`）

| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `BypassIP` | `string` / `"127.0.0.1,172.31.254.8"` | 免驗證 IP 白名單（逗號分隔，由 `BypassIpFilter` 進行精確 IP 比對而非子字串比對），同時用於 `GlobalDefenseMiddleware` 免 Token 放行與 `MgrController` 管理端點存取控制。 |
| `ConnectionStrings:Redis` | `string` / `""`（**必填**） | Redis / Redis Sentinel 連線字串，供 `RedisConnector` 建立 `IConnectionMultiplexer` 連線池，儲存 Access/Refresh Token 狀態、線上索引與 YARP 快取快照。 |
| `ConnectionStrings:MSSQL` | `string` / `""`（**必填**） | SQL Server 資料庫連線字串，供 `SqlConnectionFactory` 讀取 YARP 動態路由／叢集／目的地設定與其他資料存取使用。 |
| `SsoWhitelist` | `string[]` / `["^/*/health$", ...]` | `PathValidatorService` 啟動時預先編譯之**全域靜態**免登入驗證路徑正規表示式清單（不分大小寫）；符合任一規則（例如健康檢查、公開資源與靜態檔副檔名）即直接略過 Token 驗證。若需針對單一受保護網站動態調整是否要求 Token 或設定路徑 Regex 白名單，應透過後台 `ssoproxymgr` 的 Routes 設定（`dbo.proxy_route.require_token` / `bypass_path_patterns`）管理。 |
| `ReverseProxyCache:RedisKey` | `string` / `"ssoproxy:reverseproxy:config"` | `ReverseProxyConfigService` 將資料庫載入的 YARP 路由快照寫入 Redis 時使用的鍵名（當啟動或重載無法連線 DB 時作為容錯備援來源）。 |
| `ReverseProxyCache:ExpiryMinutes` | `int` / `1440` | YARP 反向代理設定於 Redis 快取的存活時間（分鐘，預設 24 小時）；若設為 `<= 0` 則不設定過期時間。 |

---

## 9. 注意事項與限制

- `LoginService` 目前仍使用固定測試帳密；正式環境建議改接實際身分驗證後端。
- `GlobalDefenseMiddleware` 負責驗證 Token、API/整頁分流（`401 + SSO-003` vs 3B 無感續期）與路徑放行；`SecurityFilterMiddleware` 負責攻擊 payload 攔截。
- 安全過濾器會拒絕明顯惡意內容，但不可過度寬鬆；合法 HTTP Headers 如 `Accept: text/html, */*` 應被視為正常值。
- `Jwe:Secret`、`CaptchaService:ApiKey`、Redis 密碼與資料庫連線字串應由環境變數或 Secret Management 注入，不可明文寫入版控設定檔。
- Docker Compose 的 `healthcheck` 會監控 `/health` 端點，保證 proxy 已就緒再啟動上游 Nginx。

---

## 10. 文件版本

- 版本：v2.3.0
- 更新日期：2026-12-17
- 狀態：已同步實作現況，新增路由層級 `require_token` 開關、`bypass_path_patterns` 免驗證路徑樣式與 `/api/auth/me` 綠色通道說明。