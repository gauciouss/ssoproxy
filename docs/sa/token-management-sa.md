# Token 管理系統分析文件 (System Analysis, SA)

> **Feature Slug：** `token-management`  
> **版本 / 日期：** `v1.2` / `2026-12-29`（拆分自 `2026-11-29-token-management-design.md`；新增 `UC-05`）  
> **狀態：** `已實作 (Implemented)`  
> **對應需求：** [../requirements/token-management.md](../requirements/token-management.md)  
> **關聯文件：**
> - SD：[../sd/token-management-sd.md](../sd/token-management-sd.md)
> - 測試案例：[../testing/token-management-test-cases.md](../testing/token-management-test-cases.md)

---

## 1. 系統邊界與上下文 (System Context & Scope)

本功能橫跨 `ssoproxymgr`（管理後台 UI 與 BFF）與 `ssoproxy`（邊緣代理、Token 生命週期與 Redis 索引維護），**嚴格維持 `ssoproxymgr` 不直連 Redis** 的單向 API 邊界。

```mermaid
flowchart LR
    Admin["系統管理員瀏覽器"] -->|"Cookie 認證 (/Token, /api/tokens)"| Mgr["ssoproxymgr (MVC + BFF)"]
    Mgr -->|"Bearer SsoproxyAccessToken (/api/Mgr/tokens*)"| Proxy["ssoproxy (Active-Active 節點)"]
    Proxy -->|"讀寫 Token 與反向索引"| Redis["Redis Sentinel 集區"]
    Webview["App WebView / 外部請求"] -->|"1. API 取 Token (/api/auth/token)<br/>2. 帶 Bearer Header 導向 test3.gd.com"| Proxy
    Proxy -->|"驗證通過轉發 (移除 Authorization、注入 X-User-Info)"| Target3["test3.gd.com (target-web3 / eTreasury)"]
```

* **`ssoproxymgr` 職責**：管理員登入驗證（`[Authorize]`）、Token 管理畫面呈現、自我撤銷風險提醒、BFF 請求轉發與錯誤碼對應。
* **`ssoproxy` 職責**：簽發／移除 Token 時同步維護反向索引、清理過期索引、提供受 `GlobalDefenseMiddleware` 保護的 `/api/Mgr/tokens*` 管理 API。
* **Redis Sentinel 職責**：跨節點共享 Token 狀態與反向索引，確保任一節點執行撤銷後全叢集即時生效。
* **`test3.gd.com (target-web3 / eTreasury)` 職責**：受 `ssoproxy` 保護之 Nuxt 3 SSR 目標站，經由 YARP 依 Host 路由接收驗證通過之請求，透過 `X-User-Info` 或同源 `sso_token` Cookie 搭配 `/api/auth/me` 維持使用者登入態。

---

## 2. 使用案例分析 (Use Cases)

### `UC-01`：查詢線上 `idno` 清單與篩選（對應 `REQ-01`、`REQ-02`）
* **參與者 (Actor)：** 已登入 `ssoproxymgr` 的系統管理員
* **觸發事件 (Trigger)：** 進入 `/Token` 頁面、點擊「重新整理」、「查詢」、「清除」或切換分頁
* **前置條件 (Preconditions)：** 管理員已完成 `ssoproxymgr` 登入且 Session 中具備有效的 `SsoproxyAccessToken`
* **主要成功流程 (Main Flow)：**
  1. 前端呼叫 `ssoproxymgr` BFF `GET /api/tokens?idno={keyword}&page={page}&pageSize=100`。
  2. `ssoproxymgr` 附加 `Authorization: Bearer <SsoproxyAccessToken>` 轉發至 `ssoproxy` 的 `GET /api/Mgr/tokens`。
  3. `ssoproxy` 先依目前時間戳清除已過期的 `idno` 索引，再依 Score 由大到小取出清單。
  4. 若有 `idno` 關鍵字，執行不區分大小寫的包含篩選。
  5. 逐筆檢核候選 `idno` 底下的有效 Token（惰性清理已自然過期的單筆成員），計算有效數、時間摘要與遮罩明細，並回傳分頁結果。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（管理員憑證失效）：** `ssoproxy` 回傳未授權，BFF 映射為 `401 Unauthorized` 並提示重新登入。
  * **E2（`ssoproxy` 服務無回應或逾時）：** BFF 映射為 `503 Service Unavailable`。
* **後置條件 (Postconditions)：** 畫面更新目前線上 `idno` 表格與分頁資訊；已自然過期的殘留索引已被清理。

### `UC-02`：強制過期指定 `idno` 全部 Token（對應 `REQ-03`、`REQ-05`）
* **參與者 (Actor)：** 系統管理員
* **觸發事件 (Trigger)：** 點擊指定 `idno` 列的「強制過期」並在確認 Modal 中點擊確認
* **前置條件 (Preconditions)：** 已選定目標 `idno`
* **主要成功流程 (Main Flow)：**
  1. 前端比對目標 `idno` 是否與目前登入帳號相同；若相同，於 Modal 顯示紅色自我撤銷警告。
  2. 確認後前端呼叫 `POST /api/tokens/revoke-idno`（JSON Body 帶 `idno`）。
  3. `ssoproxymgr` 轉發至 `ssoproxy` 的 `POST /api/Mgr/tokens/revoke-idno`。
  4. `ssoproxy` 讀取該 `idno` 對應集合中的所有 `tokenId`，逐一刪除 Token 本體與 Metadata，並移除該 `idno` 集合與全域線上索引。
  5. 回傳實際撤銷筆數與撤銷時間，前端顯示提示訊息並重新載入列表。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（`idno` 為空白）：** 回傳 `GDExCode.InvalidInput`（BFF 對應 `400 Bad Request`）。
  * **E2（目標 `idno` 已無有效 Token）：** 安全完成清理索引並回傳 `RevokedCount = 0`。
* **後置條件 (Postconditions)：** 該 `idno` 的所有既有 Token 於所有 `ssoproxy` 節點立即失效。

### `UC-03`：檢視明細並強制過期單筆 Token（對應 `REQ-04`）
* **參與者 (Actor)：** 系統管理員
* **觸發事件 (Trigger)：** 點擊「檢視」開啟明細 Modal，並對指定 Token 點擊「單筆強制過期」
* **前置條件 (Preconditions)：** 該 `idno` 至少有一筆有效 Token
* **主要成功流程 (Main Flow)：**
  1. 明細 Modal 顯示每筆 Token 的 `MaskedToken`、簽發時間、到期時間與剩餘秒數。
  2. 確認撤銷後前端呼叫 `POST /api/tokens/revoke-token`（JSON Body 帶 `tokenId`）。
  3. `ssoproxy` 透過 `tokenId` 刪除對應 Token 與 Metadata，並從 `idno` 集合移除該成員。
  4. 若該 `idno` 集合仍有其他有效 Token，則重新計算該 `idno` 於全域索引的 Score 並保留；若已無剩餘有效 Token，則一併移除集合與全域線上索引。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（`tokenId` 與 `token` 均為空白）：** 回傳 `GDExCode.InvalidInput`。
  * **E2（目標 Token 已提前過期或不存在）：** 仍嘗試清理殘留索引並回傳 `Revoked = false`。
* **後置條件 (Postconditions)：** 僅指定 Token 立即失效，其餘裝置 Token 不受影響。

### `UC-04`：簽發／登出時同步維護反向索引（系統內部案例）
* **參與者 (Actor)：** `LoginService` / `AuthController` 等既有點位
* **主要成功流程 (Main Flow)：**
  1. 呼叫 `AddTokenAsync` 寫入 Token 時，自動由 JWE 解密取得 `sub`（`idno`）、`iat`、`exp`，同步寫入 Token Metadata、`idno` Token 集合與全域線上 `idno` 排序集合（取最晚到期時間為 Score）。
  2. 呼叫 `RemoveTokenAsync` 登出或移除 Token 時，同步刪除 Token、Metadata，並更新或清理該 `idno` 的反向索引。

### `UC-05`：透過 API 取得有效 Token 並透過 HTTP Header 導向 `test3.gd.com`
* **參與者 (Actor)：** Native App（內嵌 WebView）、外部整合系統或 API 用戶端
* **觸發事件 (Trigger)：** 呼叫端需以非網頁表單（免圖形驗證碼）方式完成身分驗證，並直接將使用者導向受保護目標站 `test3.gd.com`（例如 `http(s)://test3.gd.com/etreasury/index`）
* **前置條件 (Preconditions)：**
  1. 呼叫端具備有效之登入帳密（如 `LoginService` 認證帳號）。
  2. `ssoproxy` 之 YARP 動態路由已啟用 `test3.gd.com` 指向 `target-web3`（`etreasury`）且該路由受 Token 驗證保護（`require_token = true`）。
* **主要成功流程 (Main Flow)：**
  1. 呼叫端發起 `POST /api/auth/token`（JSON Body 帶入 `username` 與 `password`）向 `ssoproxy` 請求簽發 Token。
  2. `ssoproxy`（`AuthController` → `LoginService` → `TokenService`）驗證帳密成功後，簽發有效之 JWE Access Token（及 Refresh Token），並依 `UC-04` 同步寫入 Redis 與 `idno` 反向索引，回傳包含 `token`（與 `refreshToken`）之標準 `ResponseEntity`（`00-000`）。
  3. 呼叫端取得有效 Access Token 後，將其寫入 HTTP 請求標頭 `Authorization: Bearer <AccessToken>`，並透過 WebView 載入或受控轉導機制導向 `test3.gd.com`（例如 `/etreasury/index`）。
  4. 請求進入 `ssoproxy` 的 `GlobalDefenseMiddleware`，優先自 `Authorization: Bearer` 標頭擷取 Token，呼叫 `TokenService.ValidateTokenAsync` 檢核 JWE 完整性、有效期限及 Redis 活躍狀態（確認未被 `UC-02` / `UC-03` 撤銷）。
  5. 驗證通過後，`GlobalDefenseMiddleware` 移除原始 `Authorization` 標頭（避免憑證洩漏至下游）、注入對應使用者之 `X-User-Info` 標頭、剝離任何 Refresh Cookie，並交由 YARP 依 Host 路由轉發至 `test3.gd.com`。
  6. `test3.gd.com` 接收已驗證請求並回應受保護頁面內容。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（API 取 Token 帳密無效或缺失）：** `POST /api/auth/token` 回傳 `SSO-005`（帳號或密碼錯誤）或 `SSO-007`（帳密為空），呼叫端中止導向流程。
  * **E2（Token 已於管理後台遭強制撤銷，對應 `UC-02` / `UC-03`）：** Redis 查無活躍紀錄，`GlobalDefenseMiddleware` 驗證失敗並記錄 `[SSO_AUTH_FAIL]`；因請求攜帶 `Authorization` 標頭（屬 API / Bearer 分支），回傳 HTTP `401 Unauthorized`（`SSO-001`），拒絕轉發至 `test3.gd.com`。
  * **E3（Token 已過期）：** `TokenService` 檢核 JWE 已到期（`SSO-003`），`GlobalDefenseMiddleware` 回傳 HTTP `401 Unauthorized`（`SSO-003`），呼叫端應呼叫刷新 API 或重新取得 Token 後再導向。
  * **E4（Header 格式不合法或 Token 遭竄改）：** 缺少合法 `Bearer ` 格式或 JWE 驗簽／解密失敗時，回傳 HTTP `401 Unauthorized`（`SSO-001`）。
  * **E5（HTTP Redirect 遺失自訂 Header 或導向後頁內子請求缺少 Cookie）：** 標準瀏覽器執行 HTTP `302 Redirect` 時不會自動跨跳轉保留自訂 `Authorization` 標頭，且 `test3.gd.com`（Nuxt 3 `auth.global.ts`）於後續 CSR／SSR 請求（如 `/api/session/check`、`/api/auth/me`）依賴 `sso_token` Cookie；若未於進入頁面時完成 Cookie 銜接或未由 WebView 持續帶入憑證，後續請求將觸發 `[SSO_MISSING_TOKEN]` 並被導向 `/Home/SsoLogin?returnUrl=...`（須於後續 SD 設計中明確定義 Header-to-Cookie 橋接或 WebView 銜接規格）。
* **後置條件 (Postconditions)：**
  * 呼叫端憑藉 API 簽發之有效 Token 成功通過 `ssoproxy` 邊緣防禦並進入 `test3.gd.com`。
  * 該筆 Token 已納入 Redis 反向索引，可即時於 `ssoproxymgr` `/Token` 頁面查詢（`UC-01`）及強制撤銷（`UC-02` / `UC-03`）。
  * 下游 `test3.gd.com` 不會收到原始 `Authorization` 標頭，僅依賴安全邊界注入之 `X-User-Info` 或受控憑證機制。

---

## 3. 業務流程與狀態轉換 (Business Flow & State Machine)

```mermaid
stateDiagram-v2
    [*] --> Active: AddTokenAsync (簽發並建立索引)
    Active --> Active: 同 idno 新增其他裝置 Token (更新最大 Score)
    Active --> Expired: TTL 到期 (Redis 自動淘汰)
    Expired --> Purged: 查詢時惰性清理 / ZREMRANGEBYSCORE
    Active --> Revoked: 單筆撤銷或整帳號強制過期
    Revoked --> Purged: 同步刪除 Token、Meta 與空索引
    Purged --> [*]
```

---

## 4. 商業規則與資料檢核 (Business Rules)

| 規則編號 | 對應需求 | 規則內容 | 違反時的處理方式 |
| :--- | :--- | :--- | :--- |
| `BR-01` | `REQ-01` | 分頁參數 `page` 最小為 `1`；`pageSize` 預設 `100`，最小 `1`、最大上限 `200`。 | 超過範圍時由 Service 自動夾限（Clamp），避免單頁查詢過大。 |
| `BR-02` | `REQ-02` | `idno` 篩選條件採 `OrdinalIgnoreCase` 子字串比對，空白輸入視為不篩選（列出全部線上 `idno`）。 | 自動 `Trim()` 處理；空白等同查全體。 |
| `BR-03` | `REQ-03` | 撤銷整帳號時，`idno` 為必填且不可為純空白。 | 回傳 `GDExCode.InvalidInput`（HTTP `400`）。 |
| `BR-04` | `REQ-04` | 撤銷單筆 Token 時，`tokenId` 或 `token` 至少須提供其一（優先使用 `tokenId`）。 | 兩者皆空時回傳 `GDExCode.InvalidInput`（HTTP `400`）。 |
| `BR-05` | `REQ-04` | 同一 `idno` 擁有多筆 Token 時，更新全域索引 Score 須取最晚到期時間，不可因短效 Token 覆蓋長效 Token 的到期時間；移除單筆後若仍有存活 Token 須保留索引。 | 計算剩餘存活 Token 的最大到期時間重新更新 Score；僅當無任何存活 Token 時移除 `idno`。 |
| `BR-06` | `REQ-05` | 若管理員選取強制過期的 `idno` 等於目前登入帳號，UI 必須跳出額外紅色警告。 | 仍允許確認執行（例如緊急自踢），但必須先經明確警示與二次確認。 |
| `BR-07` | `UC-05` | 透過 API（`POST /api/auth/token`）簽發並以 HTTP Header 導向 `test3.gd.com` 之 Token，須與一般登入 Token 共用同一套 Redis 活躍狀態與反向索引機制；管理員於 `UC-02` / `UC-03` 撤銷後須於所有 `ssoproxy` 節點立即失效。 | 違反／失效時拒絕存取並回傳 `401 Unauthorized`（`SSO-001`）。 |
| `BR-08` | `UC-05` | 呼叫端導向 `test3.gd.com` 時僅允許透過 HTTP `Authorization: Bearer <token>` 標頭（或經安全橋接後之 `HttpOnly` Cookie）傳遞憑證，嚴禁將 Token 明文置於 URL Query String；`ssoproxy` 驗證通過轉發下游前必須移除 `Authorization` 標頭並注入 `X-User-Info`。 | 若偵測憑證缺失或無效，依請求類型回傳 `401` 或導向 `/Home/SsoLogin`。 |

---

## 5. 權限與資安分析 (Security & Authorization Matrix)

| 操作項目 | 角色 / 認證方式 | 授權檢核點 | PII / 敏感資料遮罩與稽核需求 |
| :--- | :--- | :--- | :--- |
| 開啟 `/Token` 頁面 | 已登入後台管理員（Cookie Auth） | `TokenController` `[Authorize]` | 頁面不輸出原始 JWE Token。 |
| 呼叫 BFF `/api/tokens*` | 已登入後台管理員（Cookie Auth） | `TokenApiController` `[Authorize]` + Anti-CSRF / SameSite 保護 | 僅傳遞 `idno` 與 `tokenId`（SHA-256 hex），不回傳明文 JWE。 |
| 呼叫 `ssoproxy` `/api/Mgr/tokens*` | 持有有效 `SsoproxyAccessToken` Bearer Token | `GlobalDefenseMiddleware` 驗證 Redis 有效 Token | `MgrController` 使用 `gd.Util.Profiler` 與 NLog 紀錄操作軌跡；`revoke-idno` / `revoke-token` 改走 `POST` JSON Body，避免敏感參數落入 URL / Access Log 或觸發 `SecurityFilterMiddleware`。 |
| Redis Token 儲存 | 僅 `ssoproxy` 內部存取 | 僅 `ssoproxy` 連線 Redis Sentinel | Redis Key 與索引成員均採 `SHA-256(token)` 產生的 `tokenId`，不將明文 JWE 當作 Redis Key 或 Set Member。 |
| 呼叫 `POST /api/auth/token` 取得有效 Token | 帳密認證（API 呼叫端） | `AuthController` → `LoginService` 驗證帳密並簽發 JWE | 回應加上 `Cache-Control: no-store`；Log 遮罩密碼（`[REDACTED]`）且嚴禁紀錄明文 Token。 |
| 帶 `Authorization: Bearer` 導向存取 `test3.gd.com` | 持有有效 JWE Access Token 之 WebView / 用戶端 | `GlobalDefenseMiddleware` 驗證 JWE 與 Redis 活躍狀態 | 轉發至 `test3.gd.com` 前強制移除 `Authorization` 標頭並注入 `X-User-Info`；嚴禁以 URL Query 傳遞 Token，避免外洩於瀏覽器歷史紀錄、Access Log 或 `Referer`。 |

---

## 6. 非功能需求 (Non-Functional Requirements)

| 編號 | 類別 | 具體要求 |
| :--- | :--- | :--- |
| `NFR-01` | 效能與防阻塞 | 嚴禁使用 `KEYS *` 掃描 Redis；線上名單查詢透過 Sorted Set (`ZREMRANGEBYSCORE` + `ZREVRANGEBYSCORE`) 與每帳號 Set 讀取完成。 |
| `NFR-02` | 多節點即時一致 | 透過共用 Redis Sentinel 集區刪除 Token，所有 Active-Active `ssoproxy` 節點立即可見失效狀態，無須節點間廣播或重啟。 |
| `NFR-03` | 記憶體與孤兒 Key 防護 | `ssoproxy:tokens:idno:{idno}` Set Key 寫入時同步延長 TTL 至不小於新 Token TTL，並於查詢與移除時進行惰性清理。 |
| `NFR-04` | 可觀測性與稽核 | 所有管理查詢與撤銷端點皆使用 `gd.Util.Profiler` 記錄執行時間與起迄日誌，且嚴禁於 Log 輸出 JWE 明文或加密 Secret。 |
| `NFR-05` | 向後相容性 | `ITokenService.AddTokenAsync`、`RemoveTokenAsync` 與 `ValidateTokenAsync` 既有簽章與行為維持完全相容。 |
