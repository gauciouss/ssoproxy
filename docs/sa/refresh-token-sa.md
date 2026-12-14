# Refresh Token 與過期通知機制 系統分析文件 (System Analysis, SA)

> **Feature Slug：** `refresh-token`  
> **版本 / 日期：** `v1.0` / `2026-12-14`  
> **狀態：** `已定案 (Approved)`  
> **對應需求：** [../requirements/refresh-token.md](../requirements/refresh-token.md)  
> **關聯文件：**
> - SD：[../sd/refresh-token-sd.md](../sd/refresh-token-sd.md)
> - 測試案例：[../testing/refresh-token-test-cases.md](../testing/refresh-token-test-cases.md)

---

## 1. 系統邊界與上下文 (System Context & Scope)

本功能涵蓋以下子系統之互動與邊界切分：
* **`Native App / WebView`**：以 `Authorization: Bearer` 持有 Access Token 與 Refresh Token；收到 HTTP `401` + `SSO-003` 時呼叫 `/api/auth/refresh` 換發新雙憑證並重送原請求。
* **`Browser`（存取 `target-web1` / `target-web2` / `target-web3`）**：透過 `HttpOnly` Cookie（`sso_token` 與 `sso_refresh_token`，或啟用 `__Host-` 前綴）維持工作階段。整頁導覽由 `ssoproxy` 現場無感續期（子模式 3B）；前端 SPA（`target-web3`）發起之 AJAX 請求遇過期則收到 `401 + SSO-003` 後呼叫 `/api/auth/refresh`。
* **`F5 BIG-IP LTM (Nginx)`**：負責 TLS 終止與負載平衡至多個無狀態 Active-Active `ssoproxy` 節點。
* **`ssoproxy`**：
  * `GlobalDefenseMiddleware`：執行綠色通道放行、請求分流（API vs 整頁導覽）、憑證過期通知（`401 + SSO-003`）、3B 現場自動續期、下游 `sso_refresh_token` 剝離與 `X-User-Info` 注入。
  * `AuthController` / `HomeController`：負責登入簽發雙憑證、顯式刷新（`POST /api/auth/refresh`）、`Me` 查詢過期攔截及登出連帶撤銷。
  * `MgrController`：提供既有 `ssoproxymgr` 線上清單查詢與單筆／全帳號強制撤銷 API，於底層連帶清除 Refresh Token Family。
* **`Redis Sentinel`**：儲存 Access Token、Refresh Token 雜湊主紀錄、寬限期已消耗紀錄、Family 追蹤集合與帳號索引，並透過 `GETDEL` 保證多節點併發原子性。
* **`Target Web 1 / 2 / 3`**：維持無感與精簡後端（Lean Backend），僅信任 `X-User-Info` 標頭，永遠不會收到 `sso_refresh_token`。

```mermaid
flowchart LR
    App["Native App / WebView<br/>(Bearer Mode)"] --> F5["F5 BIG-IP LTM"]
    Browser["Browser / SPA<br/>(Cookie Mode)"] --> F5
    Mgr["ssoproxymgr<br/>(管理後台)"] --> F5
    F5 --> Proxy["ssoproxy Active-Active 節點<br/>(Middleware / Auth / Home / Mgr)"]
    Proxy <-->|"GETDEL / Set / ZSet"| Redis["Redis Sentinel Pool"]
    Proxy -->|"剝離 sso_refresh_token<br/>注入 X-User-Info"| Target["Target Web 1 / 2 / 3"]
```

---

## 2. 使用案例分析 (Use Cases)

### `UC-01`：API / Bearer / AJAX 驗證過期與 `SSO-003` 通知（對應 `REQ-01`）
* **參與者 (Actor)：** Native App、SPA 前端或呼叫 `ssoproxy` API 之用戶端
* **觸發事件 (Trigger)：** 呼叫端向受保護端點或 `/api/auth/Me` 發起請求，但攜帶的 Access Token 已過期（或 Cookie 模式下 `sso_token` 已過期消失但 `sso_refresh_token` 存在）。
* **前置條件 (Preconditions)：** 請求非瀏覽器整頁導覽（屬於 Bearer、`Path` 為 `/api/*`、`Accept` 不含 `text/html` 或為 XHR）。
* **主要成功流程 (Main Flow)：**
  1. `GlobalDefenseMiddleware`（或 `AuthController.Me`）呼叫 `TokenService` 驗證憑證。
  2. `TokenService` 解密 JWE 成功，確認為合法簽發但 `UtcNow > exp`，拋出 `GDException(SsoProxyCode.TokenExpired)`。
  3. 系統判定此請求屬於 API / AJAX 分支，回傳 HTTP `401 Unauthorized` 與標準 `ResponseEntity`（`Header.Code = "SSO-003"`）。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **A1（Cookie API 且 `sso_token` 已被瀏覽器清除）：** 若請求無 `sso_token` 但帶有 `sso_refresh_token` Cookie，同樣回傳 `401` + `SSO-003`。
  * **E1（JWE 遭竄改或未過期但 Redis 已無紀錄）：** 拋出 `SsoProxyCode.InvalidToken`（`"SSO-001"`），回傳 `401` + `SSO-001`（不誘導刷新）。
  * **E2（完全無憑證）：** 回傳 `401` + `GDExCode.Unauthorized`（`"99-003"`）。
* **後置條件 (Postconditions)：** 用戶端依 `"SSO-003"` 進入 `UC-03` 刷新流程；若為 `"SSO-001"` 或 `"99-003"` 則導向重新登入。

### `UC-02`：使用者登入簽發雙憑證（對應 `REQ-02`）
* **參與者 (Actor)：** 終端使用者 / Native App
* **觸發事件 (Trigger)：** 呼叫 `POST /api/auth/token` 或提交 `POST /Login/SubmitSsoLogin`。
* **前置條件 (Preconditions)：** 帳號密碼（網頁端另含圖形驗證碼）驗證成功。
* **主要成功流程 (Main Flow)：**
  1. 系統產生新的 `familyId`、簽發 JWE Access Token（預設 30 分鐘）與高熵隨機 Refresh Token。
  2. 計算兩者雜湊鍵值並寫入 Redis，設定 Refresh Token 固定絕對截止時間 `absoluteExpiresAtUtc = now + RefreshTokenExpiryMinutes`（預設 8 小時）。
  3. API 模式回傳包含雙憑證與效期之 `ResponseEntity`；網頁表單模式透過 `Set-Cookie` 寫入 `sso_token`（30 分鐘）與 `sso_refresh_token`（8 小時，`Path=/`、`HttpOnly`），並重導向至安全 `returnUrl`。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（帳密或驗證碼錯誤）：** 維持既有錯誤處置，不產生任何憑證或索引。
* **後置條件 (Postconditions)：** 建立一條新的有效登入鏈 `familyId`，回應標頭包含 `Cache-Control: no-store`。

### `UC-03`：API / Bearer / AJAX 顯式刷新與輪換（對應 `REQ-03`、`REQ-05`、`REQ-06`）
* **參與者 (Actor)：** Native App / SPA 前端
* **觸發事件 (Trigger)：** 呼叫端發起 `POST /api/auth/refresh`（綠色通道放行，不先驗證 Access Token）。
* **前置條件 (Preconditions)：** Bearer 模式於 Body 提供 `refreshToken`；Cookie 模式於請求攜帶 `sso_refresh_token` Cookie 且通過同源 CSRF 驗證。
* **主要成功流程 (Main Flow)：**
  1. 若為 Cookie 模式，先執行 `CookieCsrfValidator` 同源檢核。
  2. 以 `SHA-256` 雜湊計算 `refreshHash`，呼叫 Redis `GETDEL` 原子搶佔 `ssoproxy:refresh:{refreshHash}`。
  3. 確認 `UtcNow < absoluteExpiresAtUtc`，依剩餘時間計算新 Access Token 效期 `min(AccessTTL, remainingTime)`。
  4. 產生全新 Access Token 與全新 Refresh Token（繼承原 `familyId` 與 `absoluteExpiresAtUtc`），寫入 Redis 並將舊 Refresh Token 之加密輪換結果寫入 `used` 紀錄（保留 `GraceWindowSeconds` 寬限期）。
  5. 若呼叫端傳入仍有效之舊 Access Token 或紀錄中有 `accessTokenId`，將其 Redis TTL 縮短至 `min(剩餘 TTL, GraceWindowSeconds)`。
  6. Bearer 模式回傳新雙憑證 JSON；Cookie 模式寫入新雙 `Set-Cookie`，回應 Body 僅回傳有效期限資訊而不含明文 `refreshToken`。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（CSRF 驗證失敗）：** 回傳 HTTP `403` + `GDExCode.Forbidden`，不消耗 Refresh Token。
  * **E2（未搶到有效紀錄，改查 `used` 紀錄且位於寬限期內）：** 進入 `UC-05` 寬限期重放路徑。
  * **E3（未搶到有效紀錄，改查 `used` 紀錄但已超過寬限期）：** 進入 `UC-05` 重放偵測吊銷路徑。
  * **E4（查無紀錄或超過 `absoluteExpiresAtUtc`）：** 拒絕請求並清除（Cookie 模式下）失效 Cookie。
* **後置條件 (Postconditions)：** 舊 Refresh Token 進入寬限期；新雙憑證即時生效；回應標頭包含 `Cache-Control: no-store`。

### `UC-04`：瀏覽器整頁導覽現場無感續期（子模式 3B）（對應 `REQ-04`、`REQ-06`）
* **參與者 (Actor)：** 網頁瀏覽器使用者（開啟 `target-web1` / `target-web2` / `target-web3`）
* **觸發事件 (Trigger)：** 瀏覽器發起整頁導覽（`GET` 且 `Accept` 含 `text/html`）並採 Cookie 驗證。
* **前置條件 (Preconditions)：** `sso_token` Cookie 驗證拋出 `TokenExpired`，或 `sso_token` 缺失但存在 `sso_refresh_token` Cookie。
* **主要成功流程 (Main Flow)：**
  1. `GlobalDefenseMiddleware` 識別請求為瀏覽器整頁導覽且有 `sso_refresh_token` Cookie。
  2. 現場呼叫 `TokenService` 執行 Refresh 輪換（含寬限期支援，防雙分頁重整誤殺）。
  3. 續期成功後：
     * 於 `Response` 寫入新的 `sso_token` 與 `sso_refresh_token` Cookie 及 `Cache-Control: no-store`。
     * 注入新取得之 `X-User-Info` 標頭，並移除 `Authorization` 標頭。
     * 改寫當次 `Request.Headers.Cookie` 中的 `sso_token` 為新值（供 Nuxt SSR 等下游同次請求讀取）。
     * 從 `Request.Headers.Cookie` 剝離 `sso_refresh_token`（及 `__Host-sso_refresh_token`），防止下游接觸 Refresh Token。
  4. 繼續執行 `_next(context)` 轉發至目標服務。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（續期失敗：Refresh Token 過期、遭撤銷或觸發 Reuse Detection）：** 刪除瀏覽器端的 `sso_token` 與 `sso_refresh_token` Cookie，並 `302 Redirect` 至 `/Home/SsoLogin?returnUrl=...`。
* **後置條件 (Postconditions)：** 瀏覽器持有最新雙憑證 Cookie，使用者無感完成頁面載入。

### `UC-05`：併發寬限期處理與重放攻擊吊銷（對應 `REQ-05`）
* **參與者 (Actor)：** 併發請求之合法用戶端或重放舊憑證之攻擊者
* **觸發事件 (Trigger)：** 同一把已輪換過的舊 Refresh Token 再次呼叫刷新。
* **前置條件 (Preconditions)：** `GETDEL` 未取回有效 Refresh Token，系統轉查 `ssoproxy:refresh:used:{refreshHash}`。
* **主要成功流程 (Main Flow)：**
  1. 若 `used` 紀錄存在且 `UtcNow <= graceUntilUtc`（預設 10 秒內）：解密 `EncryptedGraceResult` 並直接回傳該次輪換已產生的新憑證結果（維持原雙憑證不再次輪換）。
  2. 若為 3B 併發寫入瞬間（`GETDEL` 剛成功但 `used` 尚未寫入完畢）：進行極短暫重試（最多 3 次，每次 30ms）讀取 `used` 紀錄。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（超過寬限期 `UtcNow > graceUntilUtc`）：** 判定為重放攻擊，記錄 `[SSO_REFRESH_REUSE_DETECTED]`，立即刪除該 `familyId` 下的所有 Access Token 與 Refresh Token，並拋出 `GDException(SsoProxyCode.InvalidToken)`。
* **後置條件 (Postconditions)：** 合法併發請求安全通過；疑似外洩登入鏈立即終止，且不影響同 `idno` 其他裝置。

### `UC-06`：主動登出連帶撤銷（對應 `REQ-07`）
* **參與者 (Actor)：** 終端使用者 / App / SPA
* **觸發事件 (Trigger)：** 呼叫 `POST /api/auth/logout` 或網頁 `POST /Logout`。
* **前置條件 (Preconditions)：** 請求攜帶 Access Token 或 Refresh Token Cookie（Cookie 模式須通過 CSRF 檢查）。
* **主要成功流程 (Main Flow)：**
  1. 解析出所屬 `familyId`（可由 Access Token `tokenId` 反查或由 Refresh Token 紀錄反查）。
  2. 立即刪除該 `familyId` 底下所有 Access Token 與 Refresh Token（不留寬限期）。
  3. 清除瀏覽器端 `sso_token` 與 `sso_refresh_token` Cookie。
* **後置條件 (Postconditions)：** 該工作階段雙憑證徹底失效。

### `UC-07`：管理後台單筆與全帳號強制撤銷連動（對應 `REQ-07`）
* **參與者 (Actor)：** 系統管理員（透過 `ssoproxymgr` -> `MgrController`）
* **觸發事件 (Trigger)：** 呼叫 `POST /api/Mgr/tokens/revoke-token` 或 `POST /api/Mgr/tokens/revoke-idno`。
* **前置條件 (Preconditions)：** 通過管理端授權驗證。
* **主要成功流程 (Main Flow)：**
  1. **單筆強制撤銷（`revoke-token`）：** 除刪除目標 Access Token 及其線上索引外，反查其 `familyId` 並連帶吊銷該 `familyId` 的所有 Refresh Token 與剩餘關聯 Access Token；其他裝置的 `familyId` 維持不變。
  2. **依帳號全體撤銷（`revoke-idno`）：** 除刪除該 `idno` 所有 Access Token 與線上索引外，讀取該 `idno` 的所有 `familyId` 並全數吊銷所有 Refresh Token。
* **後置條件 (Postconditions)：** 被踢除之工作階段無法透過 Refresh Token 再次取得 Access Token。

---

## 3. 業務流程與狀態轉換 (Business Flow & State Machine)

以下描述單一 Refresh Token Family（登入鏈）於 Redis 中的完整狀態生命週期：

```mermaid
stateDiagram-v2
    [*] --> Active : 登入成功簽發雙憑證 (建立 familyId 與 absoluteExpiresAtUtc)
    Active --> GraceWindow : 合法輪換 (GETDEL 消耗舊 Refresh，簽發新雙憑證)
    GraceWindow --> GraceWindow : 寬限期內 (<= 10s) 併發重送舊 Refresh，回傳同一新憑證
    GraceWindow --> Consumed : 超過寬限期 (> 10s)
    Active --> AbsoluteExpired : 超過 absoluteExpiresAtUtc (預設 8h)
    Consumed --> Compromised_FamilyRevoked : 逾寬限期重送舊 Refresh (Reuse Detection)
    Active --> UserLoggedOut : 使用者主動 Logout
    Active --> AdminRevoked : 管理員單筆或依 idno 撤銷
    Compromised_FamilyRevoked --> [*] : 整條 familyId Access/Refresh 立即刪除
    AbsoluteExpired --> [*] : TTL 自然過期
    UserLoggedOut --> [*] : 整條 familyId 立即刪除
    AdminRevoked --> [*] : 整條 familyId (或全 idno) 立即刪除
```

---

## 4. 商業規則與資料檢核 (Business Rules)

| 規則編號 | 對應需求 | 規則內容 | 違反或異常時的處理方式 |
| :--- | :--- | :--- | :--- |
| `BR-01` | `REQ-01` | JWE 驗證須依序檢查：(1) 格式與 `AES-256-GCM` 解密及 `kid`/`sub` 合法性；(2) `UtcNow <= exp`；(3) Redis 存在性。 | (1) 失敗拋出 `InvalidToken (SSO-001)`；(2) 失敗拋出 `TokenExpired (SSO-003)`；(3) 失敗（已撤銷/登出）拋出 `InvalidToken (SSO-001)`。 |
| `BR-02` | `REQ-01`, `REQ-04` | 嚴格分流判定：凡帶 `Authorization: Bearer` 標頭、路徑以 `/api/` 開頭、或非 `GET` 整頁文件請求（`Accept` 不含 `text/html` 或具 `X-Requested-With` / `Sec-Fetch-Mode: cors` / `fetch`），一律歸類為 API / AJAX 請求；僅 `GET` + `Accept` 含 `text/html` + Cookie 模式歸類為瀏覽器整頁導覽。 | API / AJAX 失敗回傳 HTTP `401` + `ResponseEntity`；瀏覽器整頁導覽走 3B 續期或 `302 /Home/SsoLogin`。 |
| `BR-03` | `REQ-01`, `REQ-04` | 當請求缺少 `sso_token` Cookie 但存在 `sso_refresh_token` Cookie 時：依 `BR-02` 分流，API / AJAX 視為憑證過期，整頁導覽視為可續期。 | API / AJAX 回傳 `401` + `SsoProxyCode.TokenExpired (SSO-003)`；整頁導覽進入 3B 自動續期。 |
| `BR-04` | `REQ-02`, `REQ-03` | Refresh Token 採純固定絕對上限：`absoluteExpiresAtUtc = loginUtc + RefreshTokenExpiryMinutes`（預設 480 分鐘）。每次輪換繼承相同 `absoluteExpiresAtUtc`；新 Access Token 效期取 `min(AccessTokenExpiryMinutes, remainingSeconds)`。 | 若 `UtcNow >= absoluteExpiresAtUtc`，拒絕刷新並清除失效憑證，回傳過期錯誤。 |
| `BR-05` | `REQ-03`, `REQ-05` | 每次刷新必須使用 Redis `GETDEL` 原子取出並刪除 `ssoproxy:refresh:{oldHash}`，確保同一把 Refresh Token 最多只有一個節點能搶得輪換權。 | 未搶得者不得直接簽發新憑證，必須依 `BR-06` 檢查 `used` 紀錄。 |
| `BR-06` | `REQ-05` | 輪換成功後須將舊 Refresh Token 標記至 `used` 紀錄並記錄 `graceUntilUtc = now + RefreshGraceWindowSeconds`（預設 10 秒）。未搶到 `GETDEL` 者若在短重試後讀到 `used` 且 `now <= graceUntilUtc`，回傳加密儲存之同一組新憑證結果。 | 超過 `graceUntilUtc` 仍無有效紀錄，依 `BR-07` 處置。 |
| `BR-07` | `REQ-05` | 若 `used` 紀錄存在且 `UtcNow > graceUntilUtc`，立即判定為重放攻擊（Reuse Detection），吊銷整個 `familyId` 下的所有 Access 與 Refresh Token，並從 `ssoproxy:refresh:idno:{idno}` 移除該 `familyId`。 | 記錄 `[SSO_REFRESH_REUSE_DETECTED]` 警告日誌並拋出 `GDException(SsoProxyCode.InvalidToken)`。 |
| `BR-08` | `REQ-03` | 若於舊 Access Token 尚未過期前完成刷新輪換，須將舊 Access Token 的 Redis TTL 縮短至 `min(剩餘 TTL, RefreshGraceWindowSeconds)`，使飛行中的並行 API 請求平滑完成後立即失效。 | 若縮短失敗不應掩蓋已完成的輪換，但須記錄日誌。 |
| `BR-09` | `REQ-04` | 子模式 3B 轉發請求至 YARP 下游前，無論是否觸發續期，**一律**自 `Request.Headers.Cookie` 移除 `sso_refresh_token` 與 `__Host-sso_refresh_token`；觸發續期時同步更新 `Request.Headers.Cookie` 內的 `sso_token` 為新值。 | 確保下游永遠無法取得 Refresh Token，且 Nuxt SSR 可於同次請求取得最新 Access Token。 |
| `BR-10` | `REQ-06` | 以 Cookie 呼叫 `POST /api/auth/refresh` 時必須通過同源 CSRF 驗證；驗證通過後僅以 `HttpOnly` Cookie 寫回雙憑證，回應 Body 不得包含明文 `refreshToken`。 | CSRF 驗證失敗回傳 HTTP `403` + `GDExCode.Forbidden`，且不消耗既有 Refresh Token。 |
| `BR-11` | `REQ-07` | `Logout`（API 與網頁）、`RevokeSingleTokenAsync` 與 `RevokeTokensByIdnoAsync` 皆須立即刪除對應 `familyId`（或全帳號所有 `familyId`）的 Refresh Token 與 `used` 紀錄。 | 撤銷後舊 Refresh Token 立即失效，不可再刷新。 |
| `BR-12` | `REQ-06` | 所有憑證簽發、顯式刷新及 3B 觸發自動續期之回應，皆須設定 `Cache-Control: no-store` 與 `Pragma: no-cache`。 | 防止代理伺服器或瀏覽器快取含新憑證之回應。 |

---

## 5. 權限與資安分析 (Security & Authorization Matrix)

| 操作項目 | 角色 / 認證方式 | 授權與安全檢核點 | Cookie / 資料保護與稽核需求 |
| :--- | :--- | :--- | :--- |
| **登入簽發雙憑證** | 匿名（帳密 + 網頁圖形驗證碼） | 帳密校驗、Captcha 一次性驗證、Antiforgery（表單） | `sso_token`（30m）與 `sso_refresh_token`（8h）皆採 `HttpOnly`、`SameSite=Lax`、依 TLS 設 `Secure`、`Cache-Control: no-store`。 |
| **API / AJAX 驗證** | `Bearer` 或 `sso_token` Cookie | 路徑白名單、IP 白名單、JWE 解密 + Redis 存在性 | 轉發下游前移除 `Authorization` 與 `sso_refresh_token`，注入 `X-User-Info`。 |
| **顯式刷新 (`POST /api/auth/refresh`)** | Bearer（JSON Body `refreshToken`）或 Cookie（`sso_refresh_token`） | 綠色通道免 Access Token 驗證；Cookie 模式強制 `CookieCsrfValidator` 同源檢核 | Redis 僅存 `SHA-256(refreshToken)`；寬限期結果以獨立 HKDF subkey `AES-256-GCM` 加密；Cookie 模式 Body 不回傳明文 `refreshToken`。 |
| **整頁 3B 無感續期** | `GET` + `Accept: text/html` + `sso_refresh_token` Cookie | 僅限瀏覽器整頁導覽；使用與 API 共用之原子輪換與寬限期引擎 | 轉發下游前剝離 `sso_refresh_token`；更新 `Request` Cookie 供 SSR 讀取；失敗則刪雙 Cookie 並導登入頁。 |
| **登出 / 後台撤銷** | 使用者或 `BypassIpFilter` 管理端 | Cookie 模式登出強制 `CookieCsrfValidator`；`MgrController` 受 `BypassIpFilter` 保護 | 立即清除整條 `familyId`（無寬限期）；依 `CODING_GUIDELINE.md` 僅遮罩密碼/卡號，記錄結構化稽核日誌。 |

---

## 6. 非功能需求 (Non-Functional Requirements)

| 編號 | 類別 | 具體要求 |
| :--- | :--- | :--- |
| `NFR-01` | 效能 / Redis 複雜度 | 驗證與刷新路徑嚴禁使用 Redis `KEYS *` 或全庫掃描；所有索引查詢與單鏈吊銷須為 $O(1)$ 或僅遍歷該 `familyId` / `idno` 成員（$O(k)$）。 |
| `NFR-02` | Active-Active 併發安全 | 多節點 `ssoproxy` 平行運作下，透過 Redis `GETDEL` 原子性與寬限期加密快取確保雙分頁同時刷新或併發 API 請求不重複發放多條分歧 Refresh Token。 |
| `NFR-03` | 高可用與異常轉換 | 依賴 Redis Sentinel 故障自動切換；任何 Redis 連線或操作異常皆須記錄後轉換為 `GDException(SsoProxyCode.RedisConnectionError)`（`SSO-006`），禁止裸拋原生例外。 |
| `NFR-04` | 可觀測性 / 追蹤 | 公開方法皆須遵守 `gd.Util.Profiler` 三點式日誌（`StartLog` / `StopLog`）與結構化日誌前綴（`[SSO_TOKEN_EXPIRED]`、`[SSO_REFRESH_SUCCESS]`、`[SSO_REFRESH_GRACE_HIT]`、`[SSO_REFRESH_REUSE_DETECTED]`、`[SSO_REFRESH_FAIL]`、`[SSO_MIDDLEWARE_AUTO_REFRESH]`）。 |
| `NFR-05` | 向後相容性 | `GET /api/Mgr/tokens`、`POST /api/auth/token` 及既有 `ITokenService` 公開方法簽章維持向下相容，確保 `ssoproxymgr` 與既有整合端無痛升級。 |
