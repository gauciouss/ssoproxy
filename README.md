# SSO Proxy

以 .NET 10、Redis Sentinel 與 YARP 建置的 SSO 邊緣代理 PoC。系統在受保護網站前集中處理登入、Token 驗證與請求轉發，Target Web 不需要自行實作完整的登入流程。

> 本文件描述目前原始碼與 Docker Compose 的實際行為。較早期的設計草稿可參考 [ssoproxy/README.md](ssoproxy/README.md)。

## 本次變更範圍

- 以 `sso-poc-nginx` 取代 F5 模擬服務，Nginx 透過主機 `80` 對外提供入口，並以 Round Robin 分流至兩個 Proxy。
- Proxy 僅使用 Docker 內網 `80`，加入 healthcheck，Nginx 會等待兩個 Proxy 就緒後才啟動。
- `test1.gd.com` 與 `test2.gd.com` 分別轉發至 target-web1、target-web2，根路徑與非根路徑都支援。
- MVC 登入路由與 YARP catch-all 路由分離；登入成功後會回到原始目標路徑。
- CSS、JS 與 `/lib/` 靜態資源免登入驗證，不會被 302 導向登入頁。
- 登入 Cookie 設定為 `.gd.com` 共用網域，登入一個 managed domain 後可存取其他 managed domain。
- 補齊 Redis database、路徑驗證與登入 Controller 的 DI 註冊，避免 Proxy 啟動或請求時解析失敗。
- 新增統一請求安全過濾器 `SecurityFilterMiddleware`，針對 path / query / header / cookie / form 做 SQL Injection 與 XSS 檢查。

## 目錄

- [SA：系統架構](#sa系統架構)
- [SD：軟體設計與請求流程](#sd軟體設計與請求流程)
- [ssoproxymgr SA：管理後台系統架構](#ssoproxymgr-sa管理後台系統架構)
- [ssoproxymgr SD：管理後台軟體設計與流程](#ssoproxymgr-sd管理後台軟體設計與流程)
- [啟動與測試](#啟動與測試)
- [目前限制與注意事項](#目前限制與注意事項)

## SA：系統架構

### 系統定位

`ssoproxy` 是部署在 Docker 內的 ASP.NET Core MVC / Reverse Proxy，主要負責：

1. 提供瀏覽器、WebView 或 App 使用的登入頁與 Token API。
2. 從 Redis 讀取 Token 對應的使用者資訊。
3. 驗證受保護請求的 `Authorization: Bearer <token>`。
4. 驗證成功後保留 `Authorization`，由 `/api/Auth/Me` 取得目前使用者資訊。
5. 透過 YARP 依 Host 將請求轉發到不同的 Target Web。

### 部署拓撲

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
	DB[MySQL 8.0]
	W1[target-web1]
	W2[target-web2]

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
	P1 -. 預留 DAO .-> DB
	P2 -. 預留 DAO .-> DB
```

### 元件與責任

| 元件 | 實作位置 | 責任 |
| --- | --- | --- |
| Web Host 與 DI | [ssoproxy/Program.cs](ssoproxy/Program.cs) | 註冊 MVC、Redis、DAO、服務與 YARP，建立 Middleware pipeline。 |
| 安全過濾器 | [SecurityFilterMiddleware.cs](ssoproxy/Middleware/SecurityFilterMiddleware.cs) | 先於業務邏輯執行，掃描 path / query / header / cookie / form，攔截 SQL Injection 與 XSS 攻擊。 |
| 全域防禦 | [GlobalDefenseMiddleware.cs](ssoproxy/Middleware/GlobalDefenseMiddleware.cs) | 判斷免驗證路徑、檢查 Token、保留 Authorization，缺少或失效 Token 時導向登入頁。 |
| 路徑驗證 | [PathValidatorService.cs](ssoproxy/Services/PathValidatorService.cs) | 處理登入路徑與 `SsoWhitelist` Regex 白名單。 |
| 登入服務 | [LoginService.cs](ssoproxy/Services/Auth/LoginService.cs) | 驗證帳密、產生加密格式 Token、將使用者 JSON 寫入 Redis。 |
| Token 服務 | [TokenService.cs](ssoproxy/Services/Auth/TokenService.cs) | 查詢、儲存與刪除 Redis Token。 |
| Redis 連線 | [RedisConnector.cs](ssoproxy/Database/Redis/RedisConnector.cs) | 透過 Sentinel 找尋 Master，並提供連線重試。 |
| API 登入 | [TokenController.cs](ssoproxy/Controllers/TokenController.cs) | 提供 `POST /api/Token`。 |
| 使用者資訊 API | [AuthController.cs](ssoproxy/Controllers/AuthController.cs) | 提供 `GET /api/Auth/Me`，以 Authorization Token 查詢目前使用者資訊。 |
| 網頁登入 | [HomeController.cs](ssoproxy/Controllers/HomeController.cs) | 提供登入頁與表單提交流程。 |
| 反向代理 | YARP 設定於 [appsettings.json](ssoproxy/appsettings.json) | 依 `test1.gd.com` / `test2.gd.com` 選擇 Target Web。 |
| 邊緣入口 | [f5-ltm.conf](f5-config/f5-ltm.conf) | Nginx Load Balancer，對 Proxy 節點做 Round Robin。 |

### Docker Compose 元件

| Service | 角色 | 外部 Port |
| --- | --- | ---: |
| `sso-poc-nginx` | Nginx 唯一對外入口與 Round Robin Load Balancer | `80 -> 80` |
| `sso-poc-proxy1` / `sso-poc-proxy2` | SSO Proxy 雙節點 | 僅 Docker 內網 `80` |
| `sso-poc-redis-master` | Token 狀態主要寫入節點 | 僅內網 |
| `sso-poc-redis-slave` | Redis Replica | 僅內網 |
| `sso-poc-sentinel1` / `sso-poc-sentinel2` | Redis 主節點監控與故障轉移 | 僅內網 |
| `sso-poc-mysql` | SSO 設定資料庫 | `3306 -> 3306` |
| `sso-poc-target-web1` / `sso-poc-target-web2` | 受保護的靜態網站 | `9090 -> 80` / `9091 -> 80` |

所有服務位於 `sso-poc-secure-net`，Compose 定義的子網為 `172.31.254.0/24`。

### Redis 部署說明
用reids-sentine建立HA架構，並加入redis-replication同步master-slave的資料．
	1. docker

## SD：軟體設計與請求流程

### 啟動與 Middleware 順序

`Program.cs` 建立的主要處理順序如下：

```text
UseStaticFiles
	-> SecurityFilterMiddleware
		-> GlobalDefenseMiddleware
			-> MapControllerRoute（/Home/...）
			-> MapReverseProxy（Host-based catch-all）
```
因此所有 HTTP 請求都會先經過 `SecurityFilterMiddleware`，由中央入口檢查 URL、Query、Header、Cookie、Form 等欄位是否包含 SQL Injection 或 XSS payload；只在通過過濾後才會進入 `GlobalDefenseMiddleware` 做 Token 驗證與路徑授權。`wwwroot` 靜態資源會先於全域 Token 驗證處理；登入頁、Token API 與 `/css/`、`/js/`、`/lib/` 靜態資源由 `PathValidatorService` 放行。MVC 只處理 `/Home/...`，根路徑與其他目標路徑交由 YARP 依 Host 分流。

### 安全過濾器（SecurityFilterMiddleware）

`SecurityFilterMiddleware` 是統一的入口式安全防護層，目的在於把跨請求來源的潛在危險輸入集中在一個點處理，避免分散在 DAO、Controller 或各種檢查邏輯中。它會依序檢查：

- `request.Path`：檢查 URL 路徑中是否包含可疑的 SQL 語句或 XSS 語法。
- `request.Query`：檢查 QueryString 參數是否帶有 `OR 1=1`、`UNION SELECT`、`<script>`、`javascript:` 等危險 payload。
- `request.Headers`：檢查 `Accept`、`User-Agent`、`Referer` 等標頭值是否被誤判為危險輸入，並保留正常 HTTP header 內容不被誤殺。
- `request.Cookies`：檢查 Cookie 值是否含惡意 SQL 或 HTML/JS。
- `request.Form`：檢查提交表單中的欄位值，避免登入、查詢、API payload 直接帶入惡意內容。

一旦偵測到可疑輸入，middleware 會直接回覆 `400 Bad Request`，並記錄警告日誌，拒絕進入下一層業務邏輯。這種集中式篩選讓安全策略保持一致，同時也使後續的 `GlobalDefenseMiddleware` 和 DAO 層更容易維護。

### API 登入與 Token 建立

```mermaid
sequenceDiagram
	participant C as Client
	participant A as TokenController
	participant L as LoginService
	participant R as Redis

	C->>A: POST /api/Token<br/>username + password
	A->>L: AuthenticateAsync
	L->>L: 驗證帳密並產生 Token
	L->>R: Token -> user JSON，TTL 30 分鐘
	R-->>L: 儲存成功
	L-->>A: LoginResult
	A-->>C: ResponseEntity(Token, ExpiresInMinutes)
```

目前 PoC 的測試帳密由 `LoginService` 直接判斷：`admin / admin123`。成功後 Redis 儲存類似下列使用者資訊：

```json
{
  "Username": "admin",
  "Role": "Admin"
}
```

### 受保護請求與使用者資訊查詢

```mermaid
sequenceDiagram
	participant C as Client / WebView
	participant M as GlobalDefenseMiddleware
	participant R as Redis
	participant Y as YARP
	participant T as Target Web
	participant A as AuthController

	C->>M: Request + Authorization: Bearer token
	M->>M: 判斷路徑是否免驗證
	M->>R: 查詢 token
	R-->>M: user JSON 或空值
	alt Token 有效
		M->>M: 保留 Authorization
		M->>Y: 繼續處理
		Y->>T: 依 Host 轉發
		T-->>C: Target Web 回應
	else Token 缺少或失效
		M-->>C: 302 導向 /Home/SsoLogin
	end

	C->>M: GET /api/Auth/Me + Authorization: Bearer token
	M->>A: 通過 Middleware 後進入 Me
	A->>R: 再次查詢 token 對應的 user JSON
	R-->>A: user JSON
	A-->>C: ResponseEntity(user JSON)
```

使用者資訊不應透過 Proxy 注入的自訂 Header 傳遞給 Target Web；Client 應在需要時呼叫 `/api/Auth/Me` 取得目前登入者資訊。

### YARP 路由

| Request Host | Cluster | Target |
| --- | --- | --- |
| `test1.gd.com` | `target-web1-cluster` | `http://sso-poc-target-web1/` |
| `test2.gd.com` | `target-web2-cluster` | `http://sso-poc-target-web2/` |

路由設定位於 [ssoproxy/appsettings.json](ssoproxy/appsettings.json)，Target Web 的根目錄與非根路徑都會依 Host 轉發，例如 `test1.gd.com/targetpage.html` 會到 target-web1，`test2.gd.com/index.html` 會到 target-web2。測試頁面位於 [target-web1/index.html](target-web1/index.html)、[target-web1/targetpage.html](target-web1/targetpage.html) 與 [target-web2/index.html](target-web2/index.html)。

登入成功後設定的 `sso_token` Cookie 使用 `Domain=.gd.com`，因此 `test1.gd.com` 登入後可直接存取 `test2.gd.com`；只有符合設定網域的 Host 才會套用 Domain Cookie，localhost 或其他 Host 仍使用 host-only Cookie。

### 主要端點

| Method | Path | 說明 |
| --- | --- | --- |
| `GET` | `/Home/SsoLogin` | 顯示網頁登入頁。 |
| `POST` | `/Login/SubmitSsoLogin` | 登入表單提交 Action。 |
| `POST` | `/api/Token` | 以 JSON 帳密取得 Token。 |
| `GET` | `/api/Auth/Me` | 使用 `Authorization` Token 取得目前使用者資訊。 |
| `GET/任意` | `test1.gd.com/*` | 經驗證後轉發到 target-web1。 |
| `GET/任意` | `test2.gd.com/*` | 經驗證後轉發到 target-web2。 |

## ssoproxymgr SA：管理後台系統架構

### 系統定位

`ssoproxymgr` 是以 .NET 10 ASP.NET Core MVC 建置的獨立管理後台，與 `ssoproxy` 執行期代理節點分離，主要負責：

1. 提供管理員帳號登入驗證，並以 `HttpSession` 與 Cookie 管理登入狀態與過期控管。
2. 維護 SQL Server 中的 Reverse Proxy 路由設定（Clusters、Destinations、Routes），支援檢視 JSON 與手動發佈至 `ssoproxy` 熱更新 YARP Runtime Config。
3. 提供系統公告欄管理（CRUD 與上下架排程），並將上架中公告即時顯示於管理介面右上角。
4. 提供暫停服務業種（站停業種）設定與時間區間管理。
5. 提供系統總覽儀表板，彙整 Proxy 啟用狀態、有效公告與進行中的暫停服務業種。

### 系統拓撲與整合關係

```mermaid
flowchart LR
    Admin["管理員瀏覽器"]
    Mgr["ssoproxymgr<br/>ASP.NET Core MVC + Purple Admin"]
    Session["HttpSession<br/>DistributedMemoryCache"]
    Sql["SQL Server (MSSQL)<br/>proxy_* / bulletin_board / stop_industry"]
    Proxy["ssoproxy<br/>/api/Auth/token<br/>/api/Mgr/publish"]

    Admin --> Mgr
    Mgr <--> Session
    Mgr <--> Sql
    Mgr -->|"登入取 Token / 發佈 YARP 設定"| Proxy
    Proxy -.->|"讀取最新 Proxy 設定"| Sql
```

### 分層架構與元件責任

| 層級 | 元件 | 實作位置 | 責任 |
| --- | --- | --- | --- |
| Host 與管線 | 應用程式進入點 | [ssoproxymgr/Program.cs](ssoproxymgr/Program.cs) | 註冊 MVC、HttpSession、Cookie Auth、全域 `SessionAuthorizeFilter`、DAO 與 Service。 |
| 驗證守門 | Session 檢查 Filter | [SessionAuthorizeFilter.cs](ssoproxymgr/Filters/SessionAuthorizeFilter.cs) | 攔截所有非 `AccountController` 且未標記 `[AllowAnonymous]` 的請求，檢查 `HttpSession` 登入狀態，過期時導向登入頁或回傳 `401`。 |
| 驗證模型 | 登入 Session 模型 | [LoginUserSession.cs](ssoproxymgr/Models/LoginUserSession.cs) | 定義 `LoginUserSession` 與 `HttpSessionExtensions`（`SetLoginUser`、`GetLoginUser`、`ClearLoginUser`）。 |
| 頁面控制器 | 帳號與各功能頁面 | [AccountController.cs](ssoproxymgr/Controllers/AccountController.cs)<br/>[HomeController.cs](ssoproxymgr/Controllers/HomeController.cs)<br/>[ProxyController.cs](ssoproxymgr/Controllers/ProxyController.cs)<br/>[BulletinBoardController.cs](ssoproxymgr/Controllers/BulletinBoardController.cs)<br/>[StopIndustryController.cs](ssoproxymgr/Controllers/StopIndustryController.cs) | 處理登入／登出與系統總覽（`/`、`/index`）、Reverse Proxy、公告欄管理、站停業種設定等畫面。 |
| API 控制器 | 後台 REST API | [DashboardApiController.cs](ssoproxymgr/Controllers/DashboardApiController.cs)<br/>[ProxyManagerApiController.cs](ssoproxymgr/Controllers/ProxyManagerApiController.cs)<br/>[BulletinBoardApiController.cs](ssoproxymgr/Controllers/BulletinBoardApiController.cs)<br/>[StopIndustryApiController.cs](ssoproxymgr/Controllers/StopIndustryApiController.cs) | 提供前端 AJAX 呼叫的總覽摘要、Reverse Proxy 設定儲存／發佈、公告欄 CRUD、站停業種 CRUD API。 |
| 商業邏輯層 | Services | [ReverseProxyManagerService.cs](ssoproxymgr/Services/ReverseProxyManagerService.cs)<br/>[BulletinBoardService.cs](ssoproxymgr/Services/BulletinBoardService.cs)<br/>[StopIndustryService.cs](ssoproxymgr/Services/StopIndustryService.cs) | 執行欄位驗證、資料模型轉換、呼叫 DAO 寫入 SQL Server，以及呼叫 `ssoproxy` 發佈 API。 |
| 資料存取層 | Repository / DAO | [SqlConnectionFactory.cs](ssoproxymgr/Repository/SqlConnectionFactory.cs)<br/>[ReverseProxyConfigDao.cs](ssoproxymgr/Repository/Proxy/ReverseProxyConfigDao.cs)<br/>[BulletinBoardDao.cs](ssoproxymgr/Repository/BulletinBoard/BulletinBoardDao.cs)<br/>[StopIndustryDao.cs](ssoproxymgr/Repository/StopIndustry/StopIndustryDao.cs) | 透過 `Microsoft.Data.SqlClient` 執行參數化 SQL，操作 SQL Server 資料表。 |
| 前端介面 | 共用版面與功能頁 | [_Layout.cshtml](ssoproxymgr/Views/Shared/_Layout.cshtml)<br/>[Index.cshtml](ssoproxymgr/Views/Index.cshtml)<br/>[Proxy/Index.cshtml](ssoproxymgr/Views/Proxy/Index.cshtml)<br/>[BulletinBoard/Index.cshtml](ssoproxymgr/Views/BulletinBoard/Index.cshtml)<br/>[StopIndustry/Index.cshtml](ssoproxymgr/Views/StopIndustry/Index.cshtml)<br/>[Login.cshtml](ssoproxymgr/Views/Account/Login.cshtml) | 採用 Purple Admin 模板，提供左側功能選單、右上角即時公告欄與各模組管理介面。 |
| 日誌與效能追蹤 | Profiler 與 NLog | [Profiler.cs](gd/Util/Profiler.cs)<br/>[ssoproxymgr/nlog.config](ssoproxymgr/nlog.config) | 統一紀錄所有方法進入、回傳與例外時的參數、回傳值與執行耗時（`EXEC_TIME`）。 |

### 資料表設計總覽（SQL Server）

完整 DDL 與欄位中文說明位於 [database-config/schema.sql](database-config/schema.sql)：

| 資料表 | 主鍵 | 用途 |
| --- | --- | --- |
| `dbo.proxy_cluster` | `cluster_id` | Reverse Proxy 叢集基本設定與啟用狀態。 |
| `dbo.proxy_destination` | `destination_id`（Identity） | 各叢集對應的後端目標節點位址（FK 關聯 `proxy_cluster.cluster_id`）。 |
| `dbo.proxy_route` | `route_name` | YARP 路由規則、排序權重（`route_order`）、`match_path` 與 `match_hosts`。 |
| `dbo.bulletin_board` | `serial_no`（Identity） | 系統公告標題、內容、啟用狀態與上下架時間（`starttime`、`endtime`）。 |
| `dbo.stop_industry` | `industry_id` | 暫停服務業種代碼、名稱、啟用狀態與暫停起訖時間（`starttime`、`endtime`）。 |

## ssoproxymgr SD：管理後台軟體設計與流程

### Middleware 與 Filter 處理順序

`ssoproxymgr/Program.cs` 建立的請求處理管線順序如下：

```text
UseStaticFiles
    -> UseRouting
        -> UseSession（Cookie: ssoproxymgr.session，預設 IdleTimeout 30 分鐘）
            -> UseAuthentication（Cookie: ssoproxymgr.auth）
                -> UseAuthorization
                    -> SessionAuthorizeFilter（檢查 HttpSession 內登入資訊）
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

    Note over B,P: 階段一：登入並寫入 HttpSession
    B->>AC: POST /Account/Login（帳密）
    AC->>AC: 比對 appsettings.json ManagerAuth 帳密
    opt 非 development 環境
        AC->>P: POST /api/Auth/token
        P-->>AC: 回傳 SsoproxyAccessToken
    end
    AC->>AC: SignInAsync 寫入 Cookie（ssoproxymgr.auth）
    AC->>S: SetLoginUser（SSOPROXYMGR_LOGIN_USER）
    AC-->>B: 302 LocalRedirect 至 /index（或有效 returnUrl）

    Note over B,C: 階段二：進入其他 Controller 檢查 Session
    B->>F: 存取 /index、/Proxy、/BulletinBoard、/StopIndustry 或 /api/*
    F->>S: GetLoginUser()
    alt Session 有效
        F->>C: 放行執行目標 Action
        C-->>B: 回傳頁面或 API JSON
    else Session 不存在或已過期
        F->>F: 若仍持有 Auth Cookie 則執行 SignOutAsync
        alt 為 /api/* 請求
            F-->>B: 401 Unauthorized（前端自動導向 /Account/Login）
        else 為一般 MVC 頁面請求
            F-->>B: 302 Redirect 至 /Account/Login?returnUrl=...
        end
    end
```

### Reverse Proxy 設定儲存與發佈流程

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
    DAO->>DB: SELECT proxy_cluster / proxy_destination / proxy_route
    DB-->>UI: 回傳 JSON 並渲染可編輯表格

    UI->>API: POST /api/proxy/save 或 /api/proxy/publish
    API->>SVC: SaveConfigAsync / PublishAsync
    SVC->>DAO: 依序 Upsert Cluster / Destination / Route
    DAO->>DB: INSERT / UPDATE
    opt 選擇發佈（Publish）
        SVC->>SVC: 優先由 HttpSession 取得 SsoproxyAccessToken
        SVC->>Proxy: POST /api/Mgr/publish（Bearer Token + Payload）
        Proxy-->>SVC: 更新 YARP Runtime Config 並回傳結果
    end
    SVC-->>UI: 回傳儲存／發佈狀態
```

### 公告欄與站停業種設計要點

- **公告欄管理與右上角連動**：
  - 管理頁透過 `GET/POST/PUT/DELETE /api/bulletin` 維護 `dbo.bulletin_board`，並依目前時間與啟用狀態自動標記為「上架中」、「排程中」、「已過期」或「已停用」。
  - 共用版面 `_Layout.cshtml` 於頁面載入時呼叫 `GET /api/bulletin/active`（條件：`is_enabled = 1 AND starttime <= @now AND endtime >= @now`）呈現於右上角公告欄；公告管理頁完成異動後會呼叫 `window.refreshHeaderBulletins()` 即時更新右上角內容。
- **站停業種設定**：
  - 透過 `GET/POST/PUT/DELETE /api/stop-industry` 維護 `dbo.stop_industry`，支援業種 Upsert、快速切換啟用／停用、刪除與狀態篩選（暫停中／排程中／已結束／已停用）。
- **系統總覽**：
  - 透過 `GET /api/dashboard/summary` 彙整 Reverse Proxy、公告欄與站停業種統計；各區塊獨立容錯，單一資料表異常時不影響其他區塊顯示。

### ssoproxymgr 主要端點

| Method | Path | 說明 |
| --- | --- | --- |
| `GET` / `POST` | `/Account/Login` | 顯示登入頁與驗證帳密，成功後寫入 `HttpSession` 並導向 `/index`。 |
| `GET` | `/Account/Logout` | 清除 `HttpSession` 與驗證 Cookie 並導回登入頁。 |
| `GET` | `/`、`/index` | 系統總覽儀表板。 |
| `GET` | `/Proxy` | Reverse Proxy 設定管理頁面（含檢視 JSON、儲存與發佈）。 |
| `GET` | `/BulletinBoard` | 公告欄管理頁面。 |
| `GET` | `/StopIndustry` | 站停業種設定頁面。 |
| `GET` | `/api/dashboard/summary` | 取得總覽頁統計摘要。 |
| `GET` | `/api/proxy/config` | 讀取資料庫內 Reverse Proxy 設定。 |
| `POST` | `/api/proxy/save` | 將 Reverse Proxy 設定寫入 SQL Server。 |
| `POST` | `/api/proxy/publish` | 寫入 SQL Server 並呼叫 `ssoproxy` 更新 YARP Runtime Config。 |
| `GET` / `POST` | `/api/bulletin` | 查詢全部公告／新增公告。 |
| `GET` | `/api/bulletin/active` | 查詢目前上架中的有效公告（供右上角公告欄顯示）。 |
| `PUT` / `DELETE` | `/api/bulletin/{serialNo}` | 編輯／刪除指定編號公告。 |
| `GET` / `POST` | `/api/stop-industry` | 查詢全部站停業種／新增或更新站停業種。 |
| `PUT` / `DELETE` | `/api/stop-industry/{industryId}` | 更新／刪除指定業種代碼設定。 |

### 日誌與效能追蹤設計

- `ssoproxymgr` 全專案所有 Controller、Filter、Service、Repository 與 Session 擴充方法皆整合 `gd.Util.Profiler` 與 `NLog`：
  - **方法進入**：第一行建立 `Profiler("<完整類別與方法名稱>")`，以 `Trace` 層級呼叫 `profiler.StartLog(...)` 紀錄起始時間與傳入參數。
  - **方法結束（`return` 前）**：以 `Info` 層級呼叫 `profiler.StopLog(...)` 紀錄傳入參數、回傳值與執行耗時（`EXEC_TIME`）。
  - **例外發生（`catch`）**：以 `Error` 層級呼叫 `_logger.Error(ex, profiler.StopLog(...), ...)` 紀錄例外堆疊與傳入參數。
- **敏感資訊保護**：登入密碼以 `***` 遮罩、Token 僅紀錄存在與長度、資料庫連線僅紀錄連線名稱與資料庫名稱，不輸出連線字串密碼。

## 啟動與測試

### 啟動 SSO Proxy PoC（Docker Compose）

```bash
docker compose up -d --build
docker compose ps
docker compose logs -f sso-poc-proxy1
```

### 啟動 ssoproxymgr 管理後台（本機開發）

1. 先於 SQL Server 執行 [database-config/schema.sql](database-config/schema.sql) 建立相關資料表。
2. 確認 [ssoproxymgr/appsettings.json](ssoproxymgr/appsettings.json) 內的 `ConnectionStrings:MSSQL`、`SsoproxyApiBaseUrl`、`ManagerAuth`（以及可選的 `Session:IdleTimeoutMinutes`）。
3. 啟動服務：

```bash
dotnet run --project ssoproxymgr/ssoproxymgr.csproj
```

4. 開啟瀏覽器進入 `http://localhost:5000/`（未登入將自動導向 `/Account/Login`）。

對外入口預設為 `http://localhost`。若使用 Host-based YARP 路由，先將下列網域指向本機：

```text
127.0.0.1 test1.gd.com test2.gd.com
```

API Token 測試範例：

```bash
curl -X POST http://test1.gd.com/api/Token \
  -H 'Content-Type: application/json' \
  -d '{"username":"admin","password":"admin123"}'
```

登入後可測試不同目標路徑：

```bash
curl -H 'Host: test1.gd.com' --cookie 'sso_token=<token>' http://127.0.0.1/targetpage.html
curl -H 'Host: test2.gd.com' --cookie 'sso_token=<token>' http://127.0.0.1/index.html
```

## 建立離線開發環境
為了執行docker build時不要去 cr.microsoft.com/dotnet/sdk:10.0-alpine 抓image以及nuget，先執行
### 1. 把基礎image檔放到本機的container repos

```
docker pull mcr.microsoft.com/dotnet/sdk:10.0-alpine
docker pull mcr.microsoft.com/dotnet/aspnet:10.0-alpine
```
### 2. 把會用的的.dotnet library先用nuget抓下來
```
dotnet restore
```

## 離線 Docker 打包與交付方式

當專案需要搬到一台不連網的電腦執行時，建議採用「整份 Compose 專案 + 相關 Docker Image」的交付方式，而不是只帶來源碼。這樣最容易維持相同的服務名稱、網路設定與環境變數。

### 1. 在有網路的建置機上先建置映像

```bash
cd E:\workstation\ssoproxy
docker compose build
docker compose up -d
```

若想確認目前建好的 image：

```bash
docker image ls
```

### 2. 匯出成 tar 檔，便於搬運

```bash
docker save -o sso-proxy-offline-images.tar \
  ssoproxy-sso-poc-proxy1:latest \
  ssoproxy-sso-poc-proxy2:latest \
  nginx:alpine \
  redis:7.2-alpine \
  mcr.microsoft.com/mssql/server:2022-latest \
  mcr.microsoft.com/dotnet/aspnet:10.0-alpine \
  mcr.microsoft.com/dotnet/sdk:10.0-alpine
```

這個 tar 檔可直接複製到離線環境使用。

### 3. 需要一併帶走的專案檔

離線機器不只需要 Docker image，還要帶走 Compose / 設定 / 掛載資料夾，否則容器啟動時可能因為路徑或配置缺失失敗。建議一併攜帶：

```text
./docker-compose.yml
./ssoproxy/
./redis-config/
./f5-config/
./target-web1/
./target-web2/
./ssoproxy/logs/
```

### 4. 在離線機器上載入映像

```bash
docker load -i sso-proxy-offline-images.tar
docker image ls
```

### 5. 在離線機器上啟動整套系統

```bash
cd <交付專案資料夾>
docker compose up -d --build
```

若要用單一 App image 交付（只搬運 Proxy 本體），可另外執行：

```bash
cd E:\workstation\ssoproxy
docker build -f ssoproxy/dockerfile -t ssoproxy:offline .
docker save -o ssoproxy-offline-app.tar ssoproxy:offline
```

但這種做法只適合單一應用，不適合目前的整套 Redis + Sentinel + SQL + Nginx + Proxy 架構。這個專案最穩定的交付方式，是整套 Docker Compose 專案與所有依賴 image 一起搬運。

### 6. 離線環境驗證

```bash
docker compose ps
docker compose logs -f sso-poc-proxy1
```

若 Proxy 與 Nginx 都健康，表示離線交付包可正常啟動。使用 `curl` 或瀏覽器驗證 `http://localhost`、`http://test1.gd.com`、`http://test2.gd.com` 是否正確轉發。

## 目前限制與注意事項

- `LoginService` 目前使用硬編碼測試帳密，正式環境應改接實際身分服務或資料庫。
- `AuthController.Me` 會以 `Authorization` Token 再次查詢 Redis；Target Web 不會收到使用者資訊 Header。
- 登入頁表單統一提交至 `/Login/SubmitSsoLogin`；舊的 `/Home/SubmitSsoLogin` 白名單項目暫時保留以相容既有請求。
- MySQL DAO 已建立，但目前登入流程未使用 `SsoDao` 讀取帳密或 Token 設定。
- 網頁登入與 API 登入成功後都會設定 `sso_token` HttpOnly Cookie，效期與 Token 相同（目前 30 分鐘）；Target Web 透過 `/api/Auth/Me` 取得使用者資訊，不需要讀取 Token。
- 驗證碼由前端產生並透過 Hidden Field 回傳，正式環境應改為伺服器端保存與驗證。
- `Jwe:Secret`、Redis 密碼與 MySQL 密碼目前存在設定檔或 Compose 範例中，正式環境應改用 Secret 管理。
- `SecurityFilterMiddleware` 為中央安全過濾器，會檢查 SQL Injection 與 XSS；在維護過程中，不應直接把合法 HTTP headers（例如 `Accept: text/html, */*`）當成惡意輸入。
- Compose 中 Nginx upstream 使用 Proxy 服務名稱與容器內 `80` Port；Proxy 不發布主機 Port，外部流量統一由 Nginx 的主機 `80` 入口進入。
- `docker-compose.yml` 的 MySQL 與 Redis 服務沒有對外暴露完整管理介面，預期由同一個 Docker network 內的 Proxy 使用。

## 相關文件

- [ssoproxy/README.md](ssoproxy/README.md)：SSO Proxy 既有系統設計草稿。
- [ssoproxymgr/README.md](ssoproxymgr/README.md)：管理後台操作與啟動說明。
- [ssoproxy/appsettings.json](ssoproxy/appsettings.json)：YARP、Redis、MySQL 與白名單設定。
- [ssoproxymgr/appsettings.json](ssoproxymgr/appsettings.json)：管理後台資料庫連線、登入帳密與 `ssoproxy` API 位址設定。
- [docker-compose.yml](docker-compose.yml)：本機 PoC 服務拓撲。
- [database-config/schema.sql](database-config/schema.sql)：資料庫 Schema 與欄位中文說明。

