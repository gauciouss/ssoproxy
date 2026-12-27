# SSO Proxy

以 .NET 10、YARP 動態反向代理、3 節點 Redis Sentinel HA（`quorum = 2`）與獨立圖形驗證碼服務（`captchaservice`）建置的 SSO 邊緣代理系統。系統在受保護網站（`target-web1`、`target-web2`、`target-web3 / etreasury`）前集中處理登入、驗證碼核銷、雙憑證驗證與無感續期、動態路由轉發及後台管理（`ssoproxymgr`），後端服務無須自行實作完整登入流程。

> 本文件描述目前原始碼與 [docker-compose.yml](docker-compose.yml) 的實際架構。完整規格索引請參考 [docs/README.md](docs/README.md)，各子系統細節請見 [相關文件](#相關文件)。

## 核心架構特色

- **Nginx 邊緣負載平衡**：`sso-poc-nginx` 為唯一對外入口（`:80`），以 Round Robin 分流至 `sso_proxy_pool`（`sso-poc-proxy1/2:8080`）與 `captcha_service_pool`（`sso-poc-captcha:8080`），並於邊界直接阻斷 `/captcha/internal/*` 與 `/captcha/health`（`403`）且套用第一層 IP 限流（`10r/m`, `burst=10`）。
- **3 節點 Redis Sentinel HA**：採 `1 Master + 1 Replica + 3 Sentinels`（`sso-poc-sentinel1/2/3`, `quorum = 2`），可容忍單一 Sentinel 故障而不中斷自動故障轉移（Failover）。
- **JWE 雙憑證與 3B 無感續期**：採用 AES-256-GCM 加密 JWE Access Token（預設 30 分鐘）搭配 Refresh Token Family 輪換機制（預設 480 分鐘、10 秒寬限期併發去重），支援瀏覽器整頁請求自動無感續期與 AJAX `SSO-003` / `SSO-001` 語意區分。
- **獨立圖形驗證碼服務（`captchaservice`）**：公開挑戰產生端點經 Nginx 轉發，內部核銷端點由 `ssoproxy` 經內網以 API Key 呼叫，結合 Redis 雜湊儲存與一次性消耗防重放。
- **SQL Server + Redis 動態 YARP 路由**：路由設定存放於 SQL Server（MSSQL），啟動時載入並快取至 Redis（`ssoproxy:reverseproxy:config`），可透過 `ssoproxymgr` 熱發佈至所有 `ssoproxy` 節點。
- **管理後台（`ssoproxymgr`）**：提供總覽儀表板、Reverse Proxy 路由設定與發佈、**Token 管理與強制撤銷**、系統公告欄與暫停服務業種管理。
- **安全強化**：內建 `SecurityHeadersMiddleware`、`SecurityFilterMiddleware`（SQLi/XSS）、`Antiforgery`（`X-CSRF-TOKEN`）、`CookieCsrfValidator`（Origin/Referer 檢核）、`DataProtection` 具名 Volume（`ssoproxy-dp-keys`）持久化、預設 Host-only Cookie（可透過 `SSO_COOKIE_DOMAIN` 調整）。
- **完整測試與壓測套件**：涵蓋 .NET xUnit / Vitest 單元測試、Playwright E2E 回歸測試（`E2E-TC-01` ~ `E2E-TC-23`）與 k6 壓力/限流/HA 容錯演練套件（`PERF-TC-01` ~ `PERF-TC-14`）。

## 目錄

- [SA：系統架構](#sa系統架構)
- [SD：軟體設計與請求流程](#sd軟體設計與請求流程)
- [ssoproxymgr SA：管理後台系統架構](#ssoproxymgr-sa管理後台系統架構)
- [ssoproxymgr SD：管理後台軟體設計與流程](#ssoproxymgr-sd管理後台軟體設計與流程)
- [啟動與測試](#啟動與測試)
- [離線開發與 Air-gapped Docker 交付](#離線開發與-air-gapped-docker-交付)
- [目前限制與注意事項](#目前限制與注意事項)
- [相關文件](#相關文件)

## SA：系統架構

### 系統定位

`ssoproxy` 是部署於 Docker 內網的 .NET 10 ASP.NET Core MVC / YARP Reverse Proxy，主要負責：

1. 提供瀏覽器、WebView 或 App 使用的登入頁（`/Home/SsoLogin`）與 Auth API（`/api/auth/*`）。
2. 整合 `captchaservice` 執行登入圖形驗證碼核銷。
3. 簽發並於 Redis 驗證 JWE Access Token 與 Refresh Token Family，執行瀏覽器 3B 無感續期與重放偵測。
4. 透過 YARP 依 Host 動態轉發請求至受保護目標站（`target-web1`、`target-web2`、`etreasury`）。
5. 提供管理端 API（`/api/Mgr/*`）供 `ssoproxymgr` 執行路由熱發佈與活躍 Token 查詢/撤銷。

### 部署拓撲

```mermaid
flowchart LR
    Client["瀏覽器 / WebView / App"]
    Admin["管理員瀏覽器"]
    LB["sso-poc-nginx (:80)<br/>Round Robin / 403 Block / Rate Limit"]
    P1["sso-poc-proxy1 (:8080)<br/>172.31.254.11"]
    P2["sso-poc-proxy2 (:8080)<br/>172.31.254.12"]
    Cap["sso-poc-captcha (:8080)<br/>172.31.254.13"]
    Mgr["sso-poc-mgr (:5001 -> :8080)<br/>172.31.254.8"]
    S1["Redis Sentinel 1 (:26379)"]
    S2["Redis Sentinel 2 (:26379)"]
    S3["Redis Sentinel 3 (:26379)"]
    RM["Redis Master (:6379)"]
    RR["Redis Replica (:6379)"]
    Sql["SQL Server (MSSQL)"]
    W1["target-web1 (:9090 -> :80)"]
    W2["target-web2 (:9091 -> :80)"]
    W3["etreasury / target-web3<br/>(Nuxt 3 SSR, :9092 -> :80)"]

    Client --> LB
    LB -->|"sso_proxy_pool"| P1
    LB -->|"sso_proxy_pool"| P2
    LB -->|"captcha_service_pool"| Cap
    P1 -->|"Internal Verify (API Key)"| Cap
    P2 -->|"Internal Verify (API Key)"| Cap
    P1 --> S1 & S2 & S3
    P2 --> S1 & S2 & S3
    Cap --> S1 & S2 & S3
    S1 & S2 & S3 --> RM
    RM -. "replication" .-> RR
    P1 & P2 --> Sql
    Admin --> Mgr
    Mgr <--> Sql
    Mgr -->|"Publish / Token Revoke"| P1 & P2
    P1 & P2 --> W1 & W2 & W3
```

### 元件與責任

| 元件 | 實作位置 | 責任 |
| --- | --- | --- |
| Web Host 與 DI | [ssoproxy/Program.cs](ssoproxy/Program.cs) | 註冊 MVC、Antiforgery、DataProtection、ForwardedHeaders、HSTS、Redis、DAO、Service、動態 YARP 與 `/health`。 |
| 安全回應標頭 | [SecurityHeadersMiddleware.cs](ssoproxy/Middleware/SecurityHeadersMiddleware.cs) | 統一輸出 `X-Frame-Options: DENY`、`Content-Security-Policy`、`Referrer-Policy`、`Permissions-Policy` 並移除伺服器指紋。 |
| 安全過濾器 | [SecurityFilterMiddleware.cs](ssoproxy/Middleware/SecurityFilterMiddleware.cs) | 先於驗證執行，掃描 path / query / header / cookie / form 攔截可疑 SQL Injection 與 XSS 輸入。 |
| 全域防禦中介軟體 | [GlobalDefenseMiddleware.cs](ssoproxy/Middleware/GlobalDefenseMiddleware.cs) | 判斷免驗證與路由授權政策、驗證 Access Token、執行 3B 瀏覽器無感續期、AJAX 回傳 `401`（`SSO-001` / `SSO-003`）。 |
| 路徑驗證服務 | [PathValidatorService.cs](ssoproxy/Services/PathValidatorService.cs) | 處理登入/公開路徑與 `SsoWhitelist` Regex 白名單（支援索引鍵與 JSON 陣列格式）。 |
| 路由授權政策服務 | [RouteAuthPolicyService.cs](ssoproxy/Services/Auth/RouteAuthPolicyService.cs) | 依動態路由設定決定路徑需驗證或匿名放行。 |
| 登入與雙憑證服務 | [LoginService.cs](ssoproxy/Services/Auth/LoginService.cs)<br/>[TokenService.cs](ssoproxy/Services/Auth/TokenService.cs) | 驗證帳密、簽發 JWE AES-256-GCM Access Token 與 Refresh Token Family，處理輪換、寬限期併發、撤銷與查詢。 |
| 驗證碼整合與服務 | [CaptchaService.cs](ssoproxy/Services/Auth/CaptchaService.cs)<br/>[CaptchaServiceProxy.cs](ssoproxy/Proxy/CaptchaServiceProxy.cs)<br/>[captchaservice/Controllers/](captchaservice/Controllers/) | 透過內網 `HttpClient` 呼叫獨立 `captchaservice` 核銷一次性驗證碼；`captchaservice` 負責 PNG 繪圖、雜湊儲存與第二層限流。 |
| 動態反向代理設定 | [ReverseProxyConfigService.cs](ssoproxy/Services/Proxy/ReverseProxyConfigService.cs)<br/>[DynamicProxyConfigProvider.cs](ssoproxy/Proxy/DynamicProxyConfigProvider.cs) | 啟動時自 MSSQL 載入並寫入 Redis 快取（`ssoproxy:reverseproxy:config`），支援接收發佈通知即時熱更新 YARP。 |
| Redis 連線管理 | [RedisConnector.cs](ssoproxy/Repository/Redis/RedisConnector.cs)<br/>[RedisDatabase.cs](ssoproxy/Repository/Redis/RedisDatabase.cs) | 透過 Sentinel 探索 `mymaster`、建立連線並提供字串 / Set / SortedSet / Lua 原子操作。 |
| 認證與登入控制器 | [AuthController.cs](ssoproxy/Controllers/AuthController.cs)<br/>[HomeController.cs](ssoproxy/Controllers/HomeController.cs) | 提供 `/api/auth/token`、`/api/auth/refresh`、`/api/auth/logout`、`/api/auth/Me` 與 `/Home/SsoLogin`、`/Login/SubmitSsoLogin`、`/Logout`。 |
| 管理端 API 控制器 | [MgrController.cs](ssoproxy/Controllers/MgrController.cs) | 提供 `/api/Mgr/config`、`/api/Mgr/publish` 與 `/api/Mgr/tokens*` 供 `ssoproxymgr` 呼叫。 |
| 邊緣入口設定 | [f5-config/f5-ltm.conf](f5-config/f5-ltm.conf) | Nginx Load Balancer 正式設定：Pool 輪詢、`/captcha/internal/*` 與 `/captcha/health` 阻斷（`403`）、IP 限流。 |

### Docker Compose 元件

所有服務皆位於 `sso-poc-secure-net`（`172.31.254.0/24`）：

| Service | Container Name | 固定 IP / 角色 | 對外 Port（Host -> Container） |
| --- | --- | --- | ---: |
| `sso-poc-nginx` | `sso-poc-nginx-lb` | `172.31.254.10` / 唯一對外入口、LB、限流與邊界阻斷 | `80 -> 80` |
| `sso-poc-proxy1` | `sso-poc-proxy-1` | `172.31.254.11` / SSO Proxy 節點 1 | 僅內網 `8080` |
| `sso-poc-proxy2` | `sso-poc-proxy-2` | `172.31.254.12` / SSO Proxy 節點 2 | 僅內網 `8080` |
| `sso-poc-captcha` | `sso-poc-captcha` | `172.31.254.13` / 獨立圖形驗證碼服務 | 僅內網 `8080` |
| `sso-poc-mgr` | `sso-poc-mgr` | `172.31.254.8` / 管理後台 | `5001 -> 8080` |
| `sso-poc-redis-master` | `sso-poc-redis-master` | Redis Master（AOF 持久化） | 僅內網 `6379` |
| `sso-poc-redis-slave` | `sso-poc-redis-slave` | Redis Replica（複製 Master） | 僅內網 `6379` |
| `sso-poc-sentinel1` | `sso-poc-sentinel-1` | Redis Sentinel 節點 1 | 僅內網 `26379` |
| `sso-poc-sentinel2` | `sso-poc-sentinel-2` | Redis Sentinel 節點 2 | 僅內網 `26379` |
| `sso-poc-sentinel3` | `sso-poc-sentinel-3` | Redis Sentinel 節點 3 | 僅內網 `26379` |
| `sso-poc-target-web1` | `sso-poc-target-web1` | 受保護靜態站 1（`test1.gd.com`） | `9090 -> 80` |
| `sso-poc-target-web2` | `sso-poc-target-web2` | 受保護靜態站 2（`test2.gd.com`） | `9091 -> 80` |
| `etreasury` | `etreasury` | 受保護 Nuxt 3 SSR 站（`test3.gd.com`） | `9092 -> 80` |

> **SQL Server（MSSQL）**：預設透過 `.env` 的 `SQLSERVER_ADDR` 連線外部/宿主機 MSSQL；[docker-compose.yml](docker-compose.yml) 中保留已註解的 `sso-poc-mssql2022` 與 `sso-poc-mssql-init` 範本可供本機選配啟用。

### Redis Sentinel HA 部署說明

PoC 與正式環境皆採 **1 Master + 1 Replica + 3 Sentinels（`quorum = 2`）** 的奇數架構，確保任一 Sentinel 節點故障時，其餘 2 顆仍可達成多數決完成自動故障轉移：

- 3 顆 Sentinel 皆掛載 [redis-config/sentinel.conf](redis-config/sentinel.conf)（`port 26379`、`quorum = 2`、`down-after-milliseconds 5000`、`failover-timeout 30000`、`parallel-syncs 1`）。
- 啟用 `sentinel resolve-hostnames yes` 支援動態解析 Docker 服務域名。
- PoC 容器啟動時會先將範本複製至 `/data/sentinel.conf` 再啟動 Sentinel，避免覆寫宿主機掛載範本；**正式環境**請將 `sentinel.conf` 置於持久化可寫磁碟路徑並配置 `sentinel announce-ip` / `replica-announce-ip`（詳見 [production-deployment-plan.md](docs/deployment/production-deployment-plan.md)）。
- `sso-poc-proxy1`、`sso-poc-proxy2` 與 `sso-poc-captcha` 皆透過 `ConnectionStrings__Redis` 同時指定 3 顆 Sentinel 位址（`serviceName=mymaster`）。

## SD：軟體設計與請求流程

### 啟動與 Middleware 順序

依據 [ssoproxy/Program.cs](ssoproxy/Program.cs)，實際請求處理管線如下：

```text
UseForwardedHeaders (僅信任 Security:TrustedProxies)
    -> SecurityHeadersMiddleware
        -> [可選] UseHsts + UseHttpsRedirection (依 Security:EnableHttpsEnforcement)
            -> UseStaticFiles
                -> UseRouting
                    -> SecurityFilterMiddleware
                        -> GlobalDefenseMiddleware
                            -> MapControllerRoute (Home/{action=Index}/{id?})
                            -> MapReverseProxy (YARP 動態 Host-based catch-all)
                            -> MapHealthChecks (/health, AllowAnonymous)
```

### 安全防護機制

- **`SecurityHeadersMiddleware`**：統一輸出安全標頭（含 `X-Frame-Options: DENY`、`Content-Security-Policy`、`Referrer-Policy`、`Permissions-Policy`），並由 `AddAntiforgery` 設定 `SuppressXFrameOptionsHeader = true` 避免標頭衝突；同時關閉 Kestrel `Server` 標頭。
- **`SecurityFilterMiddleware`**：集中檢查 `Path`、`Query`、`Headers`、`Cookies`、`Form` 是否包含 SQL Injection 或 XSS 特徵，偵測異常時回傳 `400 Bad Request` 並記錄告警（不誤殺合法 HTTP Header）。
- **CSRF 與 Cookie 安全**：網頁登入表單受 Antiforgery（`sso_antiforgery` / `X-CSRF-TOKEN`）保護；Cookie 模式呼叫 `/api/auth/refresh` 與 `/api/auth/logout` 時經 `CookieCsrfValidator` 驗證 `Origin` / `Referer`。
- **Data Protection 持久化**：透過具名 Volume `ssoproxy-dp-keys:/app/dp-keys` 在雙 Proxy 節點間共用金鑰，避免輪詢導致 Antiforgery 解密失敗。

### 登入與雙憑證簽發流程

```mermaid
sequenceDiagram
    participant B as "瀏覽器 / App"
    participant N as "sso-poc-nginx"
    participant C as "captchaservice"
    participant P as "ssoproxy"
    participant R as "Redis (via Sentinel)"

    Note over B,R: 網頁登入（含獨立圖形驗證碼）
    B->>N: GET /Home/SsoLogin?returnUrl=...
    N->>P: 轉發登入頁
    B->>N: POST /captcha/api/v1/challenges
    N->>C: 經 IP 限流轉發產生驗證碼
    C->>R: 儲存雜湊答案與 TTL
    C-->>B: captchaId + PNG 圖片
    B->>N: POST /Login/SubmitSsoLogin (帳密 + captchaId + code)
    N->>P: 轉發登入提交
    P->>C: POST /internal/v1/challenges/verify (API Key)
    C->>R: 原子核銷（一次性防重放）
    C-->>P: 核銷結果
    P->>R: 寫入 Access Token + Refresh Token Family
    P-->>B: Set-Cookie (HttpOnly 雙 Cookie) + 導回站內 returnUrl

    Note over B,R: API 登入（App / 自動化測試）
    B->>P: POST /api/auth/token (idno + password)
    P->>R: 寫入 Access Token + Refresh Token Family
    P-->>B: ResponseEntity (AccessToken, RefreshToken, TTL)
```

目前 PoC 測試帳號由 [LoginService.cs](ssoproxy/Services/Auth/LoginService.cs) 驗證：`Y789000130 / 0000`（及設定檔/環境變數之 `ManagerAuth` 管理員帳號）。

### 受保護請求、3B 無感續期與使用者查詢

```mermaid
sequenceDiagram
    participant C as "Client / WebView"
    participant M as "GlobalDefenseMiddleware"
    participant R as "Redis"
    participant Y as "YARP"
    participant T as "Target Web"
    participant A as "AuthController"

    C->>M: Request (sso_token Cookie 或 Authorization: Bearer)
    M->>M: 評估 SsoWhitelist 與 RouteAuthPolicy
    M->>R: 驗證 Access Token
    alt Token 有效
        M->>Y: 繼續轉發
        Y->>T: 依 Host 轉發至目標站
        T-->>C: Target Web 回應
    else Access Token 缺失且持有有效 Refresh Cookie
        alt 一般瀏覽器整頁請求
            M->>R: 執行 3B 行內原子輪換 (Refresh Family)
            M-->>Y: 補發全新雙 Cookie 並繼續轉發
        else AJAX / API 請求
            M-->>C: 401 Unauthorized (SSO-003)
        end
    else Token 遭竄改或無有效憑證
        M-->>C: 瀏覽器 302 /Home/SsoLogin 或 API 401 (SSO-001)
    end

    C->>A: GET /api/auth/Me (Bearer 或 Cookie)
    A->>R: 查詢對應使用者 JSON
    A-->>C: ResponseEntity (user JSON)
```

Target Web 不應依賴 Proxy 注入的明文身分 Header，而是透過 `/api/auth/Me` 取得目前登入者資訊。

### YARP 動態路由與 Cookie 網域

| Request Host | 對應目標服務 | 說明 |
| --- | --- | --- |
| `test1.gd.com` | `http://sso-poc-target-web1/` | 靜態測試站 1（[target-web1/](target-web1/)） |
| `test2.gd.com` | `http://sso-poc-target-web2/` | 靜態測試站 2（[target-web2/](target-web2/)） |
| `test3.gd.com` | `http://etreasury/` | Nuxt 3 SSR 應用（[target-web3/](target-web3/)） |

- 動態路由設定來源為 SQL Server（`proxy_cluster`、`proxy_destination`、`proxy_route`），啟動時載入並寫入 Redis `ssoproxy:reverseproxy:config` 快取。
- `SsoCookieDomain` 預設為空（Host-only Cookie）；若需跨子網域共用登入態，可於 `.env` 明確設定 `SSO_COOKIE_DOMAIN`（例如 `.gd.com`），但請留意跨網域 Cookie 暴露風險。

### `ssoproxy` 與 `captchaservice` 主要端點

| Service | Method | Path | 說明 |
| --- | --- | --- | --- |
| `ssoproxy` | `GET` | `/Home/SsoLogin` | 顯示網頁登入頁（含正規化 `returnUrl`）。 |
| `ssoproxy` | `POST` | `/Login/SubmitSsoLogin` | 網頁登入表單提交（含 Antiforgery 與 Captcha 核銷）。 |
| `ssoproxy` | `POST` | `/Logout` | 網頁登出並清除雙 Cookie。 |
| `ssoproxy` | `POST` | `/api/auth/token` | 以 JSON 帳密簽發 Access / Refresh Token（亦對應 `POST /api/auth`）。 |
| `ssoproxy` | `POST` | `/api/auth/refresh` | 輪換雙 Token（支援 Bearer 與同源 Cookie 模式）。 |
| `ssoproxy` | `POST` | `/api/auth/logout` | 撤銷當前 Session 並清除 Cookie。 |
| `ssoproxy` | `GET` | `/api/auth/Me` | 查詢目前登入使用者資訊。 |
| `ssoproxy` | `GET` | `/api/Mgr/config` | 取得目前動態 YARP 組態。 |
| `ssoproxy` | `POST` | `/api/Mgr/publish` | 接收並熱更新 YARP Runtime Config。 |
| `ssoproxy` | `GET` | `/api/Mgr/tokens` | 查詢活躍 Token 與 Refresh Family 清單。 |
| `ssoproxy` | `POST` | `/api/Mgr/tokens/revoke-idno` | 依 `idno` 撤銷全部活躍 Session。 |
| `ssoproxy` | `POST` | `/api/Mgr/tokens/revoke-token` | 撤銷單筆 `tokenId`。 |
| `ssoproxy` | `GET` | `/health` | 容器健康檢查端點（匿名放行）。 |
| `captchaservice` | `POST` | `/captcha/api/v1/challenges` | 對外公開產生驗證碼圖片（Nginx 轉發至 `/api/v1/challenges` 並限流）。 |
| `captchaservice` | `POST` | `/internal/v1/challenges/verify` | 內部 API Key 核銷端點（外部經 Nginx 存取 `/captcha/internal/*` 一律回傳 `403`）。 |
| `captchaservice` | `GET` | `/health` | 容器健康檢查端點（外部經 Nginx 存取 `/captcha/health` 一律回傳 `403`）。 |

## ssoproxymgr SA：管理後台系統架構

### 系統定位

`ssoproxymgr` 是以 .NET 10 ASP.NET Core MVC 建置的獨立管理後台（Docker 預設映射 `http://localhost:5001`），與執行期代理節點分離，主要負責：

1. 提供管理員登入驗證，以 `HttpSession` 與驗證 Cookie 管理登入狀態與逾時。
2. 維護 SQL Server 中的 Reverse Proxy 路由設定，支援 JSON 檢視與**多節點發佈**（`SsoproxyPublishBaseUrls`）熱更新 `ssoproxy`。
3. **Token 管理**：檢視 Redis 中的活躍 Token / Refresh Family，並支援依單筆 `tokenId` 或整個 `idno` 強制撤銷。
4. 提供系統公告欄管理（CRUD 與上下架排程），即時連動右上角公告區塊。
5. 提供暫停服務業種（站停業種）設定與時間區間管理。
6. 提供系統總覽儀表板，彙整各模組啟用與統計狀態。

### 系統拓撲與整合關係

```mermaid
flowchart LR
    Admin["管理員瀏覽器"]
    Mgr["ssoproxymgr<br/>ASP.NET Core MVC + Purple Admin"]
    Session["HttpSession<br/>DistributedMemoryCache"]
    Sql["SQL Server (MSSQL)<br/>proxy_* / bulletin_board / stop_industry"]
    P1["ssoproxy-1<br/>/api/auth/token, /api/Mgr/*"]
    P2["ssoproxy-2<br/>/api/Mgr/publish"]

    Admin --> Mgr
    Mgr <--> Session
    Mgr <--> Sql
    Mgr -->|"登入取 Token / 查詢與撤銷 Token"| P1
    Mgr -->|"多節點發佈 YARP 設定"| P1 & P2
```

### 分層架構與元件責任

| 層級 | 元件 | 實作位置 | 責任 |
| --- | --- | --- | --- |
| Host 與管線 | 應用程式進入點 | [ssoproxymgr/Program.cs](ssoproxymgr/Program.cs) | 註冊 MVC、HttpSession、Cookie Auth、全域 `SessionAuthorizeFilter`、DAO 與 Service。 |
| 驗證守門 | Session 檢查 Filter | [SessionAuthorizeFilter.cs](ssoproxymgr/Filters/SessionAuthorizeFilter.cs) | 攔截非 `AccountController` 且未標記 `[AllowAnonymous]` 的請求，逾時導向登入頁或回傳 `401`。 |
| 驗證模型 | 登入 Session 模型 | [LoginUserSession.cs](ssoproxymgr/Models/LoginUserSession.cs) | 定義 `LoginUserSession` 與 Session 讀寫擴充方法。 |
| 頁面控制器 | 各功能畫面 | [AccountController.cs](ssoproxymgr/Controllers/AccountController.cs)<br/>[HomeController.cs](ssoproxymgr/Controllers/HomeController.cs)<br/>[ProxyController.cs](ssoproxymgr/Controllers/ProxyController.cs)<br/>[TokenController.cs](ssoproxymgr/Controllers/TokenController.cs)<br/>[BulletinBoardController.cs](ssoproxymgr/Controllers/BulletinBoardController.cs)<br/>[StopIndustryController.cs](ssoproxymgr/Controllers/StopIndustryController.cs) | 處理登入／登出、總覽、Reverse Proxy、Token 管理、公告欄與站停業種頁面。 |
| API 控制器 | 後台 REST API | [DashboardApiController.cs](ssoproxymgr/Controllers/DashboardApiController.cs)<br/>[ProxyManagerApiController.cs](ssoproxymgr/Controllers/ProxyManagerApiController.cs)<br/>[TokenApiController.cs](ssoproxymgr/Controllers/TokenApiController.cs)<br/>[BulletinBoardApiController.cs](ssoproxymgr/Controllers/BulletinBoardApiController.cs)<br/>[StopIndustryApiController.cs](ssoproxymgr/Controllers/StopIndustryApiController.cs) | 提供前端 AJAX 呼叫之總覽、Proxy 儲存/發佈、Token 查詢/撤銷、公告與站停業種 API。 |
| 商業邏輯層 | Services | [ReverseProxyManagerService.cs](ssoproxymgr/Services/ReverseProxyManagerService.cs)<br/>[TokenManagerService.cs](ssoproxymgr/Services/TokenManagerService.cs)<br/>[BulletinBoardService.cs](ssoproxymgr/Services/BulletinBoardService.cs)<br/>[StopIndustryService.cs](ssoproxymgr/Services/StopIndustryService.cs) | 驗證欄位、轉換模型、寫入 SQL Server，並呼叫 `ssoproxy` 發佈與撤銷 API。 |
| 資料存取層 | Repository / DAO | [SqlConnectionFactory.cs](ssoproxymgr/Repository/SqlConnectionFactory.cs)<br/>[ReverseProxyConfigDao.cs](ssoproxymgr/Repository/Proxy/ReverseProxyConfigDao.cs)<br/>[BulletinBoardDao.cs](ssoproxymgr/Repository/BulletinBoard/BulletinBoardDao.cs)<br/>[StopIndustryDao.cs](ssoproxymgr/Repository/StopIndustry/StopIndustryDao.cs) | 以參數化 SQL 讀寫 SQL Server。 |
| 前端介面 | 共用版面與功能頁 | [_Layout.cshtml](ssoproxymgr/Views/Shared/_Layout.cshtml)<br/>[Index.cshtml](ssoproxymgr/Views/Index.cshtml)<br/>[Proxy/Index.cshtml](ssoproxymgr/Views/Proxy/Index.cshtml)<br/>[Token/Index.cshtml](ssoproxymgr/Views/Token/Index.cshtml)<br/>[BulletinBoard/Index.cshtml](ssoproxymgr/Views/BulletinBoard/Index.cshtml)<br/>[StopIndustry/Index.cshtml](ssoproxymgr/Views/StopIndustry/Index.cshtml)<br/>[Account/Login.cshtml](ssoproxymgr/Views/Account/Login.cshtml) | Purple Admin 介面，支援右上角即時公告與各模組操作。 |
| 日誌與效能追蹤 | Profiler 與 NLog | [Profiler.cs](gd/Util/Profiler.cs)<br/>[ssoproxymgr/nlog.config](ssoproxymgr/nlog.config) | 統一記錄方法進入、回傳與例外耗時（`EXEC_TIME`）。 |

### 資料表設計總覽（SQL Server）

完整 DDL 位於 [database-config/schema.sql](database-config/schema.sql)：

| 資料表 | 主鍵 | 用途 |
| --- | --- | --- |
| `dbo.proxy_cluster` | `cluster_id` | Reverse Proxy 叢集基本設定與啟用狀態。 |
| `dbo.proxy_destination` | `destination_id`（Identity） | 各叢集對應的後端目標節點位址。 |
| `dbo.proxy_route` | `route_name` | YARP 路由規則、排序權重、`match_path` 與 `match_hosts`。 |
| `dbo.bulletin_board` | `serial_no`（Identity） | 系統公告標題、內容、啟用狀態與上下架時間。 |
| `dbo.stop_industry` | `industry_id` | 暫停服務業種代碼、名稱、啟用狀態與暫停起訖時間。 |

## ssoproxymgr SD：管理後台軟體設計與流程

### Middleware 與 Filter 處理順序

```text
UseStaticFiles
    -> UseRouting
        -> UseSession (Cookie: ssoproxymgr.session，預設 IdleTimeout 30 分鐘)
            -> UseAuthentication (Cookie: ssoproxymgr.auth)
                -> UseAuthorization
                    -> SessionAuthorizeFilter (檢查 HttpSession 內登入資訊)
                        -> MVC Views / REST API Controllers
```

### 登入與 HttpSession 過期檢查流程

```mermaid
sequenceDiagram
    participant B as "管理員瀏覽器"
    participant AC as "AccountController"
    participant S as "HttpSession"
    participant P as "ssoproxy API"
    participant F as "SessionAuthorizeFilter"
    participant C as "其他 Controllers"

    B->>AC: POST /Account/Login（帳密）
    AC->>AC: 比對 ManagerAuth 帳密
    opt 非 development 環境
        AC->>P: POST /api/auth/token
        P-->>AC: 回傳 SsoproxyAccessToken
    end
    AC->>AC: SignInAsync 寫入 ssoproxymgr.auth Cookie
    AC->>S: SetLoginUser (SSOPROXYMGR_LOGIN_USER)
    AC-->>B: 302 導向 /index

    B->>F: 存取 /index、/Proxy、/Token、/BulletinBoard、/StopIndustry 或 /api/*
    F->>S: GetLoginUser()
    alt Session 有效
        F->>C: 放行執行目標 Action
    else Session 不存在或已過期
        F->>F: 清除殘留 Auth Cookie
        alt /api/* 請求
            F-->>B: 401 Unauthorized
        else 一般頁面請求
            F-->>B: 302 導向 /Account/Login
        end
    end
```

### Reverse Proxy 設定儲存與多節點發佈流程

```mermaid
sequenceDiagram
    participant UI as "Proxy/Index.cshtml"
    participant API as "ProxyManagerApiController"
    participant SVC as "ReverseProxyManagerService"
    participant DAO as "ReverseProxyConfigDao"
    participant DB as "SQL Server"
    participant Proxy as "ssoproxy /api/Mgr/publish"

    UI->>API: GET /api/proxy/config
    API->>SVC: LoadCurrentConfigAsync()
    SVC->>DAO: 查詢 Clusters / Destinations / Routes
    DAO->>DB: SELECT proxy_*
    DB-->>UI: 回傳 JSON 並渲染編輯表格

    UI->>API: POST /api/proxy/save 或 /api/proxy/publish
    API->>SVC: SaveConfigAsync / PublishAsync
    SVC->>DAO: Upsert Cluster / Destination / Route
    DAO->>DB: INSERT / UPDATE
    opt 選擇發佈（Publish）
        SVC->>Proxy: 依 SsoproxyPublishBaseUrls 逐節點 POST /api/Mgr/publish
        Proxy-->>SVC: 更新 YARP Runtime Config
    end
    SVC-->>UI: 回傳儲存／發佈結果
```

### `ssoproxymgr` 主要端點

| Method | Path | 說明 |
| --- | --- | --- |
| `GET` / `POST` | `/Account/Login` | 登入頁與帳密驗證。 |
| `GET` | `/Account/Logout` | 清除 `HttpSession` 與驗證 Cookie。 |
| `GET` | `/`、`/index` | 系統總覽儀表板。 |
| `GET` | `/Proxy` | Reverse Proxy 設定管理頁面。 |
| `GET` | `/Token` | 活躍 Token 查詢與強制撤銷頁面。 |
| `GET` | `/BulletinBoard` | 公告欄管理頁面。 |
| `GET` | `/StopIndustry` | 站停業種設定頁面。 |
| `GET` | `/api/dashboard/summary` | 總覽頁統計摘要。 |
| `GET` | `/api/proxy/config` | 讀取資料庫內 Reverse Proxy 設定。 |
| `POST` | `/api/proxy/save` | 儲存 Reverse Proxy 設定至 SQL Server。 |
| `POST` | `/api/proxy/publish` | 儲存並同步發佈至所有 `ssoproxy` 節點。 |
| `GET` | `/api/tokens` | 查詢活躍 Token 清單。 |
| `POST` | `/api/tokens/revoke-idno` | 依 `idno` 強制撤銷全部 Session。 |
| `POST` | `/api/tokens/revoke-token` | 強制撤銷單筆 `tokenId`。 |
| `GET` / `POST` | `/api/bulletin` | 查詢全部／新增公告。 |
| `GET` | `/api/bulletin/active` | 查詢上架中有效公告（右上角連動）。 |
| `PUT` / `DELETE` | `/api/bulletin/{serialNo}` | 編輯／刪除指定公告。 |
| `GET` / `POST` | `/api/stop-industry` | 查詢全部／新增或更新站停業種。 |
| `GET` | `/api/stop-industry/options` | 取得業種選項清單。 |
| `PUT` / `DELETE` | `/api/stop-industry/{industryId}` | 更新／刪除指定業種設定。 |

## 啟動與測試

### 1. 事前準備

1. 複製 [.env.example](.env.example) 為 `.env`，並填入必要參數（`JWE_SECRET`、`CAPTCHA_SSOPROXY_API_KEY`、`REDIS_PASSWORD`、`SQLSERVER_ADDR`、`MSSQL_APP_USER`、`MSSQL_PASSWORD`、`MGR_USERNAME`、`MGR_PASSWORD`）。
2. 於 SQL Server 執行 [database-config/schema.sql](database-config/schema.sql) 初始化資料表。
3. 於本機 hosts 檔（macOS/Linux: `/etc/hosts`、Windows: `C:\Windows\System32\drivers\etc\hosts`）加入對應：

```text
127.0.0.1 test1.gd.com test2.gd.com test3.gd.com
```

### 2. 啟動 Docker Compose 堆疊

```bash
docker compose up -d --build
docker compose ps
docker compose logs -f sso-poc-proxy1 sso-poc-proxy2 sso-poc-captcha
```

### 3. API 驗證範例

```bash
# 取得 Access + Refresh Token（測試帳號：Y789000130 / 0000）
curl -X POST http://test1.gd.com/api/auth/token \
  -H 'Content-Type: application/json' \
  -d '{"idno":"Y789000130","password":"0000"}'

# 查詢目前使用者資訊
curl http://test1.gd.com/api/auth/Me \
  -H 'Authorization: Bearer <accessToken>'

# 存取受保護目標站（test1 / test2 / test3）
curl -H 'Host: test1.gd.com' --cookie 'sso_token=<accessToken>' http://127.0.0.1/targetpage.html
curl -H 'Host: test2.gd.com' --cookie 'sso_token=<accessToken>' http://127.0.0.1/index.html
curl -H 'Host: test3.gd.com' --cookie 'sso_token=<accessToken>' http://127.0.0.1/etreasury/index

# 輪換 Refresh Token / 登出
curl -X POST http://test1.gd.com/api/auth/refresh \
  -H 'Authorization: Bearer <refreshToken>'
curl -X POST http://test1.gd.com/api/auth/logout \
  -H 'Authorization: Bearer <accessToken>'
```

### 4. 單元測試

```bash
dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj
dotnet test captchaservice.Tests/captchaservice.Tests.csproj
npm --prefix target-web3 test
```

### 5. Playwright E2E 自動化測試

完整說明請參考 [e2e/README.md](e2e/README.md) 與 [e2e-playwright-test-cases.md](docs/testing/e2e-playwright-test-cases.md)：

```bash
cp .env.e2e.example .env.e2e   # 填入 E2E_MGR_PASSWORD
npm run e2e:up                 # 啟動 E2E 覆寫堆疊（自動繼承 3 節點 Sentinel HA）
npm run e2e                    # 執行 E2E-TC-01 ~ E2E-TC-22
npm run e2e:webview            # 選跑 Pixel 5 手機視窗測試
E2E_TOKEN_EXPIRY_MINUTES=1 npm run e2e:up && E2E_TOKEN_EXPIRY_MINUTES=1 npm run e2e:slow  # 選跑自然過期測試 E2E-TC-23
npm run e2e:down
```

### 6. k6 壓力測試與 HA 容錯演練

完整規劃與驗收門檻請參考 [stress-test-plan.md](docs/testing/stress-test-plan.md)：

```bash
# 純容量模式（放寬雙層限流、啟用 Testing 固定碼、限制 CPU/RAM）
npm run load:up
./loadtest/scripts/collect-metrics.sh --interval 5   # 另開終端機採集資源與 NLog 摘要
npm run load:mixed       # 穩態混合流量 (PERF-TC-06)
npm run load:stress      # 階梯極限壓測 (PERF-TC-07)
npm run load:spike       # 突波衝擊測試 (PERF-TC-08)
npm run load:soak        # 長時間耐久測試 (PERF-TC-09)
npm run load:down

# 雙層限流驗證（須使用預設正式限流堆疊，勿掛載 docker-compose.loadtest.yml）
docker compose up -d --build
npm run load:ratelimit   # PERF-TC-04

# HA 容錯演練（終端機 1 跑 load:chaos，終端機 2 執行對應注入腳本）
npm run load:chaos
./loadtest/scripts/chaos-proxy-failover.sh   # PERF-TC-10
./loadtest/scripts/chaos-redis-failover.sh   # PERF-TC-11
```

### 7. 本機單獨開發啟動 `ssoproxymgr`

```bash
dotnet run --project ssoproxymgr/ssoproxymgr.csproj
```

確認 [ssoproxymgr/appsettings.json](ssoproxymgr/appsettings.json) 中的 `ConnectionStrings:MSSQL`、`SsoproxyApiBaseUrl`、`SsoproxyPublishBaseUrls` 與 `ManagerAuth`（Docker 堆疊中預設對外 Port 為 `5001`）。

## 離線開發與 Air-gapped Docker 交付

正式環境離線部署細節請參考 [production-deployment-plan.md](docs/deployment/production-deployment-plan.md)。

### 1. 預拉基礎映像檔與 NuGet 套件

```bash
docker pull mcr.microsoft.com/dotnet/sdk:10.0-alpine
docker pull mcr.microsoft.com/dotnet/aspnet:10.0-alpine
dotnet restore
```

### 2. 建置並匯出 Docker Images

```bash
docker compose build
docker image ls

docker save -o sso-proxy-offline-images.tar \
  ssoproxy-sso-poc-proxy1:latest \
  ssoproxy-sso-poc-proxy2:latest \
  ssoproxy-sso-poc-captcha:latest \
  ssoproxy-sso-poc-mgr:latest \
  etreasury:latest \
  nginx:alpine \
  redis:7.2-alpine \
  mcr.microsoft.com/dotnet/aspnet:10.0-alpine \
  mcr.microsoft.com/dotnet/sdk:10.0-alpine
```

> 若需於離線環境執行壓測或內建 MSSQL 容器，可一併匯出 `grafana/k6:latest` 與 `mcr.microsoft.com/mssql/server:2022-latest`。

### 3. 一併攜帶的設定與目錄

```text
./docker-compose.yml
./.env.example
./redis-config/
./f5-config/
./database-config/
./ssoproxy/
./captchaservice/
./ssoproxymgr/
./target-web1/
./target-web2/
./target-web3/
```

### 4. 離線環境載入與啟動驗證

```bash
docker load -i sso-proxy-offline-images.tar
docker compose up -d
docker compose ps
```

## 目前限制與注意事項

- `LoginService` 目前僅驗證硬編碼測試帳號 `Y789000130 / 0000` 及 `ManagerAuth` 管理員帳號；正式環境須介接實際身分驗證系統或資料庫。
- `redis-config/sentinel.conf` 於 PoC 每次啟動時會由唯讀掛載範本複製到容器 `/data/sentinel.conf`；正式環境必須將 `sentinel.conf` 持久化於可寫磁碟，避免重啟後遺失 Master/Epoch 狀態。
- `docker-compose.e2e.yml`、`docker-compose.loadtest.yml`、`f5-ltm.e2e.conf`、`f5-ltm.loadtest.conf` 與 `ASPNETCORE_ENVIRONMENT=Testing`（固定驗證碼）**嚴禁**部署至正式環境。
- `Jwe:Secret`、`CAPTCHA_SSOPROXY_API_KEY`、`REDIS_PASSWORD` 與 MSSQL 連線密碼皆應透過 Secret 管理機制注入，不可提交真實機密至版控。
- `docker-compose.yml` 預設連線外部 MSSQL（`SQLSERVER_ADDR`）；`sso-poc-proxy1/2`、`sso-poc-captcha`、Redis 與 Sentinel 皆僅暴露於內網 `172.31.254.0/24`，外部流量統一由 `sso-poc-nginx`（`:80`）進入。
- `SsoCookieDomain` 預設留空（Host-only Cookie）；僅在明確需要跨子網域共用登入態時才於環境變數設定 `SSO_COOKIE_DOMAIN`。

## 相關文件

- [docs/README.md](docs/README.md)：生命週期文件總索引（PRD / SA / SD / Test Cases）。
- [DESIGN.md](DESIGN.md)：全系統架構藍圖與 AI 實作規範（SSOT）。
- [CODING_GUIDELINE.md](CODING_GUIDELINE.md)：程式碼風格、Redis Key 與安全開發準則。
- [GEMINI.md](GEMINI.md)：專案核心規則與開發指令索引。
- [docs/deployment/production-deployment-plan.md](docs/deployment/production-deployment-plan.md)：正式環境部署與 3 節點 Redis Sentinel HA 規劃。
- [docs/testing/stress-test-plan.md](docs/testing/stress-test-plan.md)：k6 壓力測試計劃書與 HA 容錯演練 SOP。
- [e2e/README.md](e2e/README.md)：Playwright E2E 自動化測試操作指南。
- [captchaservice/README.md](captchaservice/README.md)：獨立圖形驗證碼服務說明。
- [ssoproxymgr/README.md](ssoproxymgr/README.md)：管理後台操作與啟動說明。
- [target-web3/README.md](target-web3/README.md)：eTreasury（Nuxt 3 SSR）目標站說明。
- [ssoproxy/README.md](ssoproxy/README.md)：SSO Proxy 模組說明文件。
