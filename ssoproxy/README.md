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
| 全域防禦 | [ssoproxy/Middleware/GlobalDefenseMiddleware.cs](Middleware/GlobalDefenseMiddleware.cs) | Token 驗證、路徑白名單、授權導向登入頁 |
| 路徑驗證 | [ssoproxy/Services/PathValidatorService.cs](Services/PathValidatorService.cs) | 處理登入與受保護路徑白名單 |
| 登入服務 | [ssoproxy/Services/Auth/LoginService.cs](Services/Auth/LoginService.cs) | 驗證帳密、產生登入結果與 Token |
| Token 服務 | [ssoproxy/Services/Auth/TokenService.cs](Services/Auth/TokenService.cs) | Token 建立、讀取與刪除 |
| DAO 範本 | [ssoproxy/Repository/DaoTemplate.cs](Repository/DaoTemplate.cs) | 依資料庫抽象方式包裝參數與 SQL 執行 |
| SQL 防護 | [ssoproxy/Repository/SqlInjectionGuard.cs](Repository/SqlInjectionGuard.cs) | SQL Injection 檢測與安全參數清理 |
| YARP 代理 | [ssoproxy/appsettings.json](appsettings.json) | Host-based routing 至 target-web1 / target-web2 |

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

## 5. 啟動與執行

```bash
docker compose up -d --build
docker compose ps
docker compose logs -f sso-poc-proxy1
```

對外網路入口為 `http://localhost`，內部由 Nginx 分流至雙 Proxy。

### 5.1 Host-based 路由設定

若要使用 Host-based YARP 路由，需在本機 host 檔加入：

```text
127.0.0.1 test1.gd.com test2.gd.com
```

### 5.2 登入與測試範例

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

## 6. Docker Compose 設定

### 6.1 服務角色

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

## 7. `appsettings.json` 組態參數說明

本節記錄 [appsettings.json](appsettings.json) 中所有設定項的用途、預設值與實作行為。正式與容器部署環境可透過環境變數覆寫任意階層參數（ASP.NET Core 以雙底線 `__` 代表冒號 `:`，例如 `Jwe__Secret`、`ConnectionStrings__Redis`）。

> **安全提醒：** 任何機密欄位（`Jwe:Secret`、`CaptchaService:ApiKey`、`DataProtection:CertificatePassword`、`ConnectionStrings:Redis`、`ConnectionStrings:MSSQL`）於 `appsettings.json` 皆刻意留空，請一律透過環境變數或 Secret Manager 注入，切勿明文提交至版本控制。

### 7.1 日誌與主機設定（`Logging` / `AllowedHosts` / `SsoCookieDomain`）

| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `Logging:LogLevel:Default` | `string` / `"Information"` | ASP.NET Core 全域預設日誌等級。 |
| `Logging:LogLevel:Microsoft.AspNetCore` | `string` / `"Warning"` | ASP.NET Core 框架內部元件的日誌等級，降低系統雜訊。 |
| `Logging:LogLevel:Yarp` | `string` / `"Information"` | YARP 反向代理模組的日誌等級，便於追蹤路由轉發與代理診斷。 |
| `AllowedHosts` | `string` / `"localhost;127.0.0.1;*.gd.com;..."` | ASP.NET Core Host Filtering 白名單（分號分隔），僅放行符合清單的 `Host` 標頭，防止 Host Header Injection（不可設為 `*`）。 |
| `SsoCookieDomain` | `string` / `""` | SSO Cookie（`sso_token` 與 `sso_refresh_token`）的跨子網域 `Domain` 屬性。留空時採預設最小範圍 **Host-Only Cookie**；若設定如 `.gd.com`（須至少含一個有效父網域且與目前請求主機相符），寫入時會一併清除舊 Host-Only Cookie，避免同名 Cookie 衝突。 |

### 7.2 JWE 與雙憑證設定（`Jwe`）

由 `TokenService` 讀取，負責 Access Token（JWE `dir` + `A256GCM`）與 Refresh Token 生命週期管理。

| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `Jwe:Secret` | `string` / `""`（**必填**） | 簽發與解密 JWE 及加密寬限期快取的主密鑰材料（經 HKDF-SHA256 分別派生 JWE 金鑰與 Refresh 寬限期金鑰）。支援純字串或 `base64:` 前綴，解碼後長度**不得少於 32 bytes（256-bit）**；缺失或不足時於啟動階段 Fail-Fast 拋出例外。 |
| `Jwe:KeyId` | `string` / `"v1"` | 寫入 JWE Protected Header 的 `kid` 識別碼；解密驗證時若此值非空，會強制比對 `kid` 完全一致，用於密鑰版本控管。 |
| `Jwe:TokenExpiryMinutes` | `int` / `30` | Access Token（JWE）與 `sso_token` Cookie 的有效期限（分鐘）。 |
| `Jwe:RefreshTokenExpiryMinutes` | `int` / `480` | Refresh Token（及 `sso_refresh_token` Cookie）的**純固定絕對上限**（分鐘，預設 8 小時）。每次輪換皆繼承初次登入的絕對截止時間；若設為 `0` 則緊急停用 Refresh Token 簽發（僅發放 Access Token）。 |
| `Jwe:RefreshGraceWindowSeconds` | `int` / `10` | Refresh Token 輪換後的併發寬限期（秒）。寬限期內重送同一把已消耗 Refresh Token 會回傳加密快取的同一組新憑證；逾寬限期重送則觸發 **Reuse Detection** 吊銷整條 `familyId` 登入鏈。此外，主動提前刷新時亦會將舊 Access Token 的 Redis TTL 縮短至此寬限期。 |

### 7.3 獨立圖形驗證碼服務（`CaptchaService`）

由 `HomeController`、`CaptchaServiceProxy` 與 `Program.cs`（Typed `HttpClient`）讀取。

| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `CaptchaService:PublicGeneratePath` | `string` / `"/captcha/api/v1/challenges"` | 傳遞給登入頁前端（`SsoLogin.cshtml`）的公開驗證碼產生端點路徑，由瀏覽器直接呼叫取得新驗證碼圖片。 |
| `CaptchaService:InternalBaseUrl` | `string` / `"http://sso-poc-captcha:8080"` | 後端伺服器對伺服器（S2S）呼叫獨立驗證碼服務內部校驗端點（`/internal/v1/challenges/verify`）的基底 URL。 |
| `CaptchaService:AppId` | `string` / `"ssoproxy"` | 呼叫圖形驗證碼服務時識別來源應用的應用程式 ID。 |
| `CaptchaService:Scene` | `string` / `"login"` | 圖形驗證碼的使用場景識別碼（供驗證碼服務隔離不同流程的挑戰題）。 |
| `CaptchaService:ApiKey` | `string` / `""`（**啟用驗證碼時必填**） | S2S 呼叫內部驗證端點所需的 API 金鑰；缺失時採 Fail-Closed 策略拒絕登入並拋出 `CaptchaServiceUnavailable`。 |
| `CaptchaService:TimeoutSeconds` | `int` / `3` | 呼叫驗證碼服務的 `HttpClient` 逾時秒數（程式內自動限制於 `1` ~ `30` 秒之間）；逾時不重試並採 Fail-Closed。 |

### 7.4 傳輸安全、Cookie 與安全標頭（`Security`）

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

### 7.5 Data Protection 金鑰持久化與加密（`DataProtection`）

由 `Program.cs` 讀取，用於跨 Active-Active 節點共享 ASP.NET Core Antiforgery Token 等 Data Protection 金鑰。

| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `DataProtection:KeyDirectory` | `string` / `""` | Data Protection 金鑰環（Key Ring）存放目錄路徑。留空時依序自動退回 `/app/dp-keys`（若存在）或執行目錄下的 `dp-keys`。多節點部署須掛載共享磁碟區。 |
| `DataProtection:CertificatePath` | `string` / `""` | 選填之 PKCS#12（`.pfx`）憑證檔案路徑；提供時將以該憑證對存放於檔案系統的 Data Protection 金鑰進行靜態加密。 |
| `DataProtection:CertificatePassword` | `string` / `""` | 解鎖上述 `CertificatePath` 憑證檔案所需的密碼（請透過環境變數或密鑰管理注入）。 |

### 7.6 存取放行、連線字串與反向代理快取（`BypassIP` / `ConnectionStrings` / `SsoWhitelist` / `ReverseProxyCache`）

| 參數路徑 | 型別 / 預設值 | 用途與行為說明 |
| :--- | :--- | :--- |
| `BypassIP` | `string` / `"127.0.0.1,172.31.254.8"` | 免驗證 IP 白名單（逗號分隔，由 `BypassIpFilter` 進行精確 IP 比對而非子字串比對），同時用於 `GlobalDefenseMiddleware` 免 Token 放行與 `MgrController` 管理端點存取控制。 |
| `ConnectionStrings:Redis` | `string` / `""`（**必填**） | Redis / Redis Sentinel 連線字串，供 `RedisConnector` 建立 `IConnectionMultiplexer` 連線池，儲存 Access/Refresh Token 狀態、線上索引與 YARP 快取快照。 |
| `ConnectionStrings:MSSQL` | `string` / `""`（**必填**） | SQL Server 資料庫連線字串，供 `SqlConnectionFactory` 讀取 YARP 動態路由／叢集／目的地設定與其他資料存取使用。 |
| `SsoWhitelist` | `string[]` / `["^/*/health$", ...]` | `PathValidatorService` 啟動時預先編譯之免登入驗證路徑正規表示式清單（不分大小寫）；符合任一規則（例如健康檢查、公開資源與靜態檔副檔名）即直接略過 Token 驗證。 |
| `ReverseProxyCache:RedisKey` | `string` / `"ssoproxy:reverseproxy:config"` | `ReverseProxyConfigService` 將資料庫載入的 YARP 路由快照寫入 Redis 時使用的鍵名（當啟動或重載無法連線 DB 時作為容錯備援來源）。 |
| `ReverseProxyCache:ExpiryMinutes` | `int` / `1440` | YARP 反向代理設定於 Redis 快取的存活時間（分鐘，預設 24 小時）；若設為 `<= 0` 則不設定過期時間。 |

---

## 8. 注意事項與限制

- `LoginService` 目前仍使用固定測試帳密；正式環境建議改接實際身分驗證後端。
- `GlobalDefenseMiddleware` 負責驗證 Token、API/整頁分流（`401 + SSO-003` vs 3B 無感續期）與路徑放行；`SecurityFilterMiddleware` 負責攻擊 payload 攔截。
- 安全過濾器會拒絕明顯惡意內容，但不可過度寬鬆；合法 HTTP Headers 如 `Accept: text/html, */*` 應被視為正常值。
- `Jwe:Secret`、`CaptchaService:ApiKey`、Redis 密碼與資料庫連線字串應由環境變數或 Secret Management 注入，不可明文寫入版控設定檔。
- Docker Compose 的 `healthcheck` 會監控 `/health` 端點，保證 proxy 已就緒再啟動上游 Nginx。

---

## 9. 文件版本

- 版本：v2.1.0
- 更新日期：2026-12-15
- 狀態：已同步實作現況，補齊 `appsettings.json` 完整參數說明（含 Refresh Token、獨立圖形驗證碼、安全標頭、Data Protection 與 YARP Redis 快取組態）。