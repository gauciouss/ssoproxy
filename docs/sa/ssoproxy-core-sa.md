# SSO Proxy 核心邊緣防禦與代理系統 系統分析文件 (System Analysis, SA)

> **Feature Slug：** `ssoproxy-core`  
> **版本 / 日期：** `v2.3.0` / `2026-12-29`  
> **狀態：** `已定案 (Approved)`  
> **說明：** 本文件由原 `ssoproxy/README.md`（v2.3.0）拆出之系統分析內容，保留完整業務邏輯、安全規則與系統邊界。  
> **關聯文件：**
> - 系統設計（SD）：[../sd/ssoproxy-core-sd.md](../sd/ssoproxy-core-sd.md)
> - 串接指南與範例：[../../ssoproxy/README.md](../../ssoproxy/README.md)
> - 專案架構藍圖：[../../DESIGN.md](../../DESIGN.md)
> - 專題 SA：[token-management-sa.md](./token-management-sa.md)、[captcha-service-sa.md](./captcha-service-sa.md)、[refresh-token-sa.md](./refresh-token-sa.md)

---

## 1. 系統概述、核心設計哲學與邊界上下文 (System Context & Scope)

### 1.1 系統概述
本系統提供一套非侵入式的邊緣防禦代理，將登入驗證、Token 管理、請求篩選與路由轉發集中在 `ssoproxy` Proxy 層，讓目標網站（Target Web）與後方業務 API 不必自行重複實作登入與身分驗證邏輯。

### 1.2 核心設計哲學
* **強大邊緣，後端放手**：安全防禦與驗證邏輯集中在 Proxy，目標應用保留純粹的業務邏輯。
* **無狀態化**：Proxy 節點可水平擴展，雙活（Active-Active）部署簡化擴容與故障轉移。
* **入口安全**：透過 `SecurityFilterMiddleware` 先驗證請求，避免危險輸入進入 Controller / DAO / YARP。
* **風險隔離**：Token 驗證、路徑白名單、路由驗證策略、Global Defense 與 Reverse Proxy 分層處理，降低攻擊面。

### 1.3 部署拓撲與系統邊界

```mermaid
flowchart LR
    Client["瀏覽器 / WebView / Native App"]
    LB["Nginx Load Balancer / F5 BIG-IP<br/>外部 80 / 443"]
    P1["ssoproxy-1"]
    P2["ssoproxy-2"]
    Cap["captchaservice"]
    S1["Redis Sentinel 1..N"]
    RM["Redis Master"]
    RR["Redis Replica"]
    W1["target-web1 / target-web2"]
    W3["target-web3 (eTreasury SSR)"]
    API["後方業務 API"]
    MSSQL["SQL Server 2022"]

    Client --> LB
    LB --> P1
    LB --> P2
    LB --> Cap
    P1 --> Cap
    P2 --> Cap
    P1 --> S1
    P2 --> S1
    S1 --> RM
    RM -. replication .-> RR
    P1 --> W1
    P1 --> W3
    P1 --> API
    P2 --> W1
    P2 --> W3
    P2 --> API
    P1 --> MSSQL
    P2 --> MSSQL
```

* **`Browser / WebView / Native App`**：終端用戶端，網頁以 `HttpOnly` Cookie 運作，Native App / API 用戶端以 `Authorization: Bearer` 運作。
* **`Nginx / F5 BIG-IP LTM`**：負責對外唯一入口、TLS 終止、負載平衡及封鎖內部管理與驗證碼內部端點。
* **`ssoproxy`**：集中執行安全過濾、Token 驗證與無感續期、憑證隔離、身分標頭注入及動態 YARP 轉發。
* **`Redis Sentinel HA`**：儲存 Access / Refresh Token 狀態、線上索引及 YARP 路由快取備援。
* **`SQL Server 2022`**：儲存 YARP 動態路由、叢集、目的地及驗證策略設定。
* **`Target Web / 後方業務 API`**：僅接收來自內網 `ssoproxy` 的受信任請求，直接讀取 `X-User-Info` 標頭識別使用者身分。

---

## 2. 使用案例分析 (Use Cases)

### `UC-01`：受保護網站整頁瀏覽與子模式 3B 現場無感續期
* **參與者 (Actor)：** 網頁瀏覽器 / WebView 使用者
* **觸發事件 (Trigger)：** 使用者以 `GET`（`Accept` 含 `text/html`）整頁導覽受保護網站（如 `target-web1`、`target-web2`、`target-web3`）。
* **前置條件 (Preconditions)：** 目標路由之 `require_token = true` 且路徑未命中免驗證白名單。
* **主要成功流程 (Main Flow)：**
  1. 請求通過入口安全掃描（`SecurityFilterMiddleware`）。
  2. `GlobalDefenseMiddleware` 讀取 `sso_token` Cookie 並驗證有效。
  3. 移除 `Authorization`、剝離 `sso_refresh_token` Cookie、注入 `X-User-Info` 後轉發下游網站。
  4. 下游網站直接回應頁面內容，並由 Proxy 補齊安全回應標頭。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **A1（Access Token 過期或缺失，但持有效 Refresh Cookie）：** 觸發 **子模式 3B 現場無感續期**，換發新雙憑證、寫入 `Set-Cookie`、`Cache-Control: no-store`，並同步更新當次轉發請求之 `X-User-Info` 與 `Cookie` Header 後直接放行下游。
  * **E1（無任何有效憑證或續期失敗）：** 清除雙 Cookie（若續期失敗），回覆 `302 Redirect` 至 `/Home/SsoLogin?returnUrl=<原路徑與查詢參數>`。
* **後置條件 (Postconditions)：** 使用者無縫取得受保護頁面，且下游永遠無法接觸 Refresh Token。

### `UC-02`：後方業務 API / AJAX / Native App 驗證與 `401 + SSO-003` 續期通知
* **參與者 (Actor)：** SPA 前端、AJAX 呼叫端或 Native App
* **觸發事件 (Trigger)：** 用戶端攜帶 `Authorization: Bearer <token>` 或同源 Cookie 呼叫後方業務 API 或 `/api/Auth/Me`。
* **前置條件 (Preconditions)：** 請求符合 API / AJAX 分流條件（見 `BR-03`）。
* **主要成功流程 (Main Flow)：**
  1. 請求通過入口安全掃描。
  2. 驗證 Access Token 有效後，移除 `Authorization`、剝離 Refresh Cookie、注入 `X-User-Info` 並轉發後方業務 API。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（完全缺少憑證）：** 回傳 `401 Unauthorized` + `ResponseEntity`（`header.code = "99-003"`，`Cache-Control: no-store`）。
  * **E2（Token 無效、竄改或已撤銷）：** 回傳 `401 Unauthorized` + `ResponseEntity`（`header.code = "SSO-001"`）。
  * **E3（Token 過期，或缺少 Access Cookie 但持有 Refresh Cookie）：** 不自動續期，直接回傳 `401 Unauthorized` + `ResponseEntity`（`header.code = "SSO-003"`，`Cache-Control: no-store`），由用戶端主動呼叫 `POST /api/auth/refresh` 換發後重試原請求。
* **後置條件 (Postconditions)：** 用戶端可精準區分「需續期（`SSO-003`）」與「需重新登入（`SSO-001` / `99-003`）」。

### `UC-03`：免驗證放行存取
* **參與者 (Actor)：** 匿名瀏覽器、健康檢查系統、管理後台（IP 白名單）或公開頁面使用者
* **觸發事件 (Trigger)：** 請求命中綠色通道、靜態資源前綴、`SsoWhitelist`、`BypassIP` 或路由層級免驗證規則。
* **主要成功流程 (Main Flow)：**
  1. 請求通過入口安全掃描。
  2. 符合 `BR-04` 任一放行條件，略過 Token 驗證直接放行本機端點或下游服務。
  3. 若透過路由策略（`require_token = false` 或 `bypass_path_patterns`）放行，必須先移除外部可能偽造的 `X-User-Info` 並剝離 Refresh Cookie。
* **後置條件 (Postconditions)：** 公開端點不被重導至登入頁，且不會收到偽造的身分標頭。

### `UC-04`：入口惡意輸入攔截
* **參與者 (Actor)：** 外部用戶端（或攻擊者）
* **觸發事件 (Trigger)：** 任一進入 `ssoproxy` 的 HTTP 請求攜帶可疑 SQL Injection、XSS 或控制字元 payload。
* **主要成功流程 (Main Flow)：**
  1. `SecurityFilterMiddleware` 掃描 `Path`、`QueryString`、`Header`、`Cookie`、`Form`。
  2. 偵測到惡意內容，直接回覆 `400 Bad Request`，阻斷請求進入 Controller / DAO / YARP。
* **後置條件 (Postconditions)：** 惡意 payload 不會抵達下游網站或資料庫。

### `UC-05`：YARP 動態路由組態載入與熱更新發佈
* **參與者 (Actor)：** `ssoproxymgr` 管理後台 / 維運人員
* **觸發事件 (Trigger)：** 服務啟動，或營運期間於後台異動路由／驗證策略並呼叫 `POST /api/Mgr/publish`。
* **主要成功流程 (Main Flow)：**
  1. 啟動時自 SQL Server 載入路由、叢集、目的地及驗證策略（`require_token`、`bypass_path_patterns`），並同步快照至 Redis 快取備援。
  2. 熱更新發佈前先檢核所有 `bypass_path_patterns` Regex 語法，通過後即時更新記憶體中的 YARP 路由。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（DB 無法連線）：** 啟動時退回讀取 Redis 快取快照。
  * **E2（Regex 語法錯誤）：** 拒絕發佈，維持既有有效路由。
* **後置條件 (Postconditions)：** 動態路由與保護策略即時生效，無須重啟 Proxy。

---

## 3. 請求處理流程與驗證分流決策 (Processing Flow & Decision Matrix)

### 3.1 請求處理流程

```mermaid
flowchart TD
    Req["HTTP Request"] --> SF["SecurityFilterMiddleware<br/>掃描 Path / Query / Header / Cookie / Form"]
    SF -->|"偵測到惡意 Payload"| Bad["400 Bad Request"]
    SF -->|"安全"| Bypass{"符合免驗證條件?<br/>(綠色通道 / 靜態資源 / Whitelist / BypassIP / 路由策略)"}
    Bypass -->|"是"| StripPub["路由策略放行時：<br/>清除 X-User-Info 與剝離 Refresh Cookie"]
    StripPub --> Forward["放行至 Controller / YARP 下游"]
    Bypass -->|"否"| Cred["萃取憑證<br/>(Bearer 優先，其次 sso_token / sso_refresh_token Cookie)"]
    Cred --> Validate["驗證 Access Token"]
    Validate -->|"有效"| Rewrite["移除 Authorization<br/>剝離 Refresh Cookie<br/>注入 X-User-Info"]
    Rewrite --> Forward
    Validate -->|"失敗 / 過期 / 缺失"| Split{"屬於 API / AJAX 請求?"}
    Split -->|"是"| Json401["回傳 401 JSON<br/>缺失: 99-003 / 無效: SSO-001 / 過期: SSO-003"]
    Split -->|"否 (瀏覽器整頁)"| CheckRef{"Access 過期/缺失<br/>且有 Refresh Cookie?"}
    CheckRef -->|"是"| Inline3B["執行 3B 現場無感續期"]
    Inline3B -->|"成功"| Rewrite
    Inline3B -->|"失敗"| ClearLogin["清除雙 Cookie -> 302 /Home/SsoLogin"]
    CheckRef -->|"否"| RedirectLogin["302 /Home/SsoLogin?returnUrl=..."]
```

### 3.2 不同驗證結果下的差異化處置

| 驗證情境 | 受保護網站（瀏覽器整頁導覽） | 後方業務 API / AJAX / Native App |
| :--- | :--- | :--- |
| **驗證成功** | 執行標頭／Cookie 改寫後轉發至受保護網站 | 執行標頭／Cookie 改寫後轉發至後方 API |
| **完全缺少 Access 與 Refresh 憑證** | `302 Redirect` 至 `/Home/SsoLogin?returnUrl=<原路徑與查詢參數>`（`[SSO_MISSING_TOKEN]`） | `401 Unauthorized` + JSON `ResponseEntity`（`header.code = "99-003"`，`Cache-Control: no-store`） |
| **Access Token 無效、遭竄改或已於 Redis 撤銷** | `302 Redirect` 至 `/Home/SsoLogin?returnUrl=...`（`[SSO_AUTH_FAIL]`） | `401 Unauthorized` + JSON `ResponseEntity`（`header.code = "SSO-001"`） |
| **Access Token 已過期（`SSO-003`），或缺少 Access Cookie 但持有 Refresh Cookie** | **觸發子模式 3B 現場無感續期**：換發新雙憑證，透過 `Set-Cookie` 寫入新 `sso_token` 與 `sso_refresh_token`、`Cache-Control: no-store`，同步更新當次請求標頭與 Cookie 後放行下游；若續期失敗則清除雙 Cookie 並 `302 Redirect` 至 `/Home/SsoLogin?returnUrl=...`。 | 不執行自動續期，直接回傳 `401 Unauthorized` + JSON `ResponseEntity`（`header.code = "SSO-003"`，`Cache-Control: no-store`）；由前端 SPA 或 App 主動呼叫 `POST /api/auth/refresh` 換發後重試原 API。 |

---

## 4. 商業規則與邊界契約 (Business Rules)

| 規則編號 | 對應案例 | 規則內容 | 違反時的處理方式 |
| :--- | :--- | :--- | :--- |
| `BR-01` | `UC-04` | 入口安全過濾須同時掃描 `Path`、`QueryString`、`Header`、`Cookie`、`Form` 的 SQL Injection、XSS 與非法控制字元，且須避免將正常 HTTP Header 值（如 `Accept: text/html, */*`）誤判為攻擊。 | 偵測到惡意輸入立即回傳 `400 Bad Request`，不放行至後續管線。 |
| `BR-02` | `UC-01`, `UC-02` | **憑證讀取順序**：Access Token 優先讀取 `Authorization: Bearer <token>`；若無則改讀 Cookie（優先 `__Host-sso_token`，其次 `sso_token`）。僅在未帶 `Authorization` 標頭（Cookie 模式）時檢查 `__Host-sso_refresh_token` 或 `sso_refresh_token`。 | 未符合順序不得覆蓋高優先來源。 |
| `BR-03` | `UC-02` | **API / AJAX 分流判定**：符合以下任一條件即歸類為 API / AJAX，否則視為瀏覽器整頁導覽：<br/>1. 帶有 `Authorization` 標頭；<br/>2. 路徑以 `/api` 開頭（不分大小寫）；<br/>3. HTTP Method 非 `GET`；<br/>4. 帶有 `X-Requested-With` 標頭；<br/>5. `Sec-Fetch-Mode` 為 `cors` 或 `fetch`；<br/>6. `Accept` 為空或不含 `text/html`。 | 依分流表回傳 `401 JSON` 或執行 `3B / 302`。 |
| `BR-04` | `UC-03`, `UC-05` | **免驗證放行與 Fail-Closed 原則**：涵蓋登入與認證綠色通道（含 `/api/auth/me`）、靜態資源前綴（`/css/`、`/js/`、`/lib/`）、全域 `SsoWhitelist`、`BypassIP` 精確比對，以及路由層級 `require_token = false` / `bypass_path_patterns`（不分大小寫、單次 Regex 逾時 100ms 防 ReDoS）。未命中 Route、Metadata 缺失、Regex 異常或逾時一律採 **Fail-Closed 預設全保護**。路由策略免驗證放行前須清除外部偽造的 `X-User-Info` 並剝離 Refresh Cookie。 | 異常或未命中一律強制驗證 Token。 |
| `BR-05` | `UC-01`, `UC-02` | **憑證隔離與身分注入契約**：受保護請求轉發下游前，必須移除 `Authorization` 標頭、完全剝離 `sso_refresh_token` / `__Host-sso_refresh_token` Cookie，並新增或覆寫 `X-User-Info` 為 Redis 中的使用者 JSON。若偵測到同名 `sso_token` 並存（Host-Only 與 `SsoCookieDomain` 衝突），僅保留有效 Token 並下發刪除舊 Host-Only Cookie 指令（`[SSO_COOKIE_HEAL]`）。 | 禁止原始 JWE 與 Refresh Token 洩漏至下游應用。 |
| `BR-06` | `UC-02` | **同源 CSRF 保護限制**：瀏覽器端以 Cookie 模式呼叫 `POST /api/auth/refresh` 或 `POST /api/Auth/logout` 時，`Origin` / `Referer` 須與目前請求 `Host` 同源（或列於 `Security:AllowedCsrfOrigins`），且 `Sec-Fetch-Site` 不得為 `cross-site`。 | 回傳 `403 Forbidden`，不消耗既有 Refresh Token。 |
| `BR-07` | `UC-01`, `UC-02` | **下游系統網路邊界隔離**：下游受保護網站與後方業務 API 應僅接受來自 `ssoproxy` 受控內網網段之流量，不得直接對外暴露並無條件信任外部傳入之 `X-User-Info`。 | 阻斷繞過 Proxy 的偽造身分攻擊。 |

---

## 5. 權限與資安分析 (Security & Authorization Matrix)

| 操作項目 | 角色 / 認證方式 | 授權檢核點 | 安全防護與稽核重點 |
| :--- | :--- | :--- | :--- |
| 存取受保護網站整頁 | Browser / WebView（`sso_token` / `sso_refresh_token` Cookie） | `GlobalDefenseMiddleware` | `HttpOnly` Cookie、3B 續期加 `Cache-Control: no-store`、剝離 Refresh Cookie |
| 呼叫後方業務 API | Native App（`Bearer`）或 SPA（Cookie） | `GlobalDefenseMiddleware` | 移除 `Authorization`、注入 `X-User-Info`、過期回 `401 + SSO-003` |
| 查詢目前登入者 `/api/auth/Me` | Cookie 或 `Bearer`（綠色通道放行至 Controller） | `AuthController.Me()` | 自行驗證避免 Middleware 預先移除 `Authorization` Header |
| 刷新雙憑證 `/api/auth/refresh` | Bearer（JSON Body）或 Cookie（同源 CSRF） | `AuthController` + `CookieCsrfValidator` | 10s 寬限期 + Reuse Detection 吊銷 `familyId`；Cookie 模式不回傳明文 `refreshToken` |
| 存取公開白名單 / `require_token = false` | 匿名或已登入 | `PathValidatorService` / `RouteAuthPolicyService` | 清除外部 `X-User-Info`、剝離 Refresh Cookie、Fail-Closed |
| 管理熱更新 `/api/Mgr/publish` | `ssoproxymgr`（`BypassIP` 白名單） | `BypassIpFilter` + Regex 語法檢核 | 限制僅管理網段可呼叫 |
| 入口安全防禦（全域） | 所有流量 | `SecurityFilterMiddleware` + `SqlInjectionGuard` | 攔截 SQLi（`OR 1=1`, `UNION SELECT`, `DROP TABLE`, `DELETE FROM`, `WAITFOR`, `DECLARE`, `EXEC`, `--`, `/* */`）與 XSS（`<script>`, `<img onerror>`, `javascript:`, `vbscript:`, `onload=`） |
| 回應安全標頭 | 所有回應 | `SecurityHeadersMiddleware` | 移除 `Server` / `X-Powered-By`；補齊 `X-Content-Type-Options: nosniff`、`X-Frame-Options`、`Referrer-Policy`、`Permissions-Policy`、`CSP`（不覆寫下游自訂 CSP） |

---

## 6. 非功能需求與已知限制 (Non-Functional Requirements & Constraints)

| 編號 | 類別 | 具體要求 |
| :--- | :--- | :--- |
| `NFR-01` | 可用性與擴展性 | Proxy 節點無狀態化，支援多節點 Active-Active 水平擴展；提供 `/health` 健康檢查端點供負載平衡器確認就緒後導入流量。 |
| `NFR-02` | 容錯與高可用 | Session 狀態由 Redis Sentinel HA 叢集承載；YARP 路由組態於 Redis 留存快取快照，DB 暫時不可用時仍可啟動與備援。 |
| `NFR-03` | 可觀測性與安全日誌 | 採結構化 JSON 日誌與 `[SSO_*]` 前綴；嚴禁在日誌、程式碼或版控設定檔中記錄明文密碼、Token、JWE Secret 或 API Key（須由環境變數或 Secret Manager 注入）。 |
| `NFR-04` | 向後相容與已知限制 | `LoginService` 目前仍使用固定測試帳密（PoC 階段）；正式上線須改接企業實際身分驗證後端。 |
