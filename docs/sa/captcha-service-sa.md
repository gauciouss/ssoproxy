# 獨立圖形驗證碼服務 系統分析文件 (System Analysis, SA)

> **Feature Slug：** `captcha-service`  
> **版本 / 日期：** `v1.0` / `2026-12-12`  
> **狀態：** `已定案 (Approved)`  
> **對應需求：** [../requirements/captcha-service.md](../requirements/captcha-service.md)  
> **關聯文件：**
> - SD：[../sd/captcha-service-sd.md](../sd/captcha-service-sd.md)
> - 測試案例：[../testing/captcha-service-test-cases.md](../testing/captcha-service-test-cases.md)

---

## 1. 系統邊界與上下文 (System Context & Scope)

本系統將圖形驗證碼能力抽離為獨立無狀態微服務（`captchaservice`），部署於內部安全網段（`sso-poc-secure-net`），採「**公開產生、內部驗證**」的混合網路邊界架構：

* **邊界閘道 (`F5 BIG-IP LTM / Nginx`)**：
  * 對外開放單一公開產生路由（`/captcha/api/v1/challenges`），並施加第一層來源 IP 限流（`limit_req`）與安全轉發標頭（`X-Real-IP`、`X-Forwarded-For`）。
  * 嚴格禁止外部流量存取 `/captcha/internal/` 等內部驗證路徑。
* **獨立圖形驗證碼服務 (`captchaservice`)**：
  * 負責多系統組態檢核（`AppId` / `Scene` / CORS）、應用層雙維度限流（Client IP + `AppId`）、題目產生（`Alphanumeric` / `Math`）、純 C# PNG 繪製、答案雜湊儲存、API Key 服務鑑權與一次性原子驗證。
  * 零資料庫（MSSQL）相依，所有設定透過組態與環境變數管理。
* **分散式快取 (`Redis Sentinel Pool`)**：
  * 與 `ssoproxy` 共用現有 Redis Sentinel 叢集，以獨立命名空間前綴（`captcha:*`）完全隔離驗證碼挑戰與限流計數資料；未來可視負載透過連線字串無縫切換至專屬 Redis 叢集。
* **呼叫端系統 (`ssoproxy` 及未來多系統如 `ssoproxymgr` / `target-web3`)**：
  * **瀏覽器端（如 `SsoLogin.cshtml`）**：透過 Nginx 公開路徑取得／重整驗證碼圖片與 `captchaId`。
  * **後端服務（如 `ssoproxy`）**：提交表單時透過內部網路攜帶專屬 `X-Api-Key` 呼叫 `captchaservice` 內部驗證端點，依驗證結果執行登入或 Fail-Closed 拒絕。

```mermaid
flowchart LR
    Browser["瀏覽器 / App WebView"]
    Nginx["F5 / Nginx LB<br/>(IP Rate Limit + 阻斷 internal)"]
    SSO["ssoproxy<br/>(SsoLogin + 後端表單驗證)"]
    OtherApp["其他接入系統<br/>(未來擴充)"]
    Captcha["captchaservice<br/>(獨立圖形驗證碼服務)"]
    Redis["Redis Sentinel Pool<br/>(captcha:* 隔離命名空間)"]

    Browser -->|"1. GET /Home/SsoLogin"| Nginx
    Nginx --> SSO
    Browser -->|"2. POST /captcha/api/v1/challenges<br/>(公開產生 / 重整)"| Nginx
    Nginx -->|"公開白名單路徑轉發"| Captcha
    Browser -->|"3. POST /Login/SubmitSsoLogin<br/>(含 captchaId + captchaInput)"| Nginx
    SSO -->|"4. POST /internal/v1/challenges/verify<br/>(內網 + X-Api-Key)"| Captcha
    OtherApp -.->|"內網 + X-Api-Key"| Captcha
    Captcha -->|"SET / GETDEL / RateLimit"| Redis
```

---

## 2. 使用案例分析 (Use Cases)

### `UC-01`：公開產生／重新整理圖形驗證碼（對應 `REQ-01`、`REQ-02`、`REQ-04`）
* **參與者 (Actor)：** 終端使用者瀏覽器 / App WebView（亦可由授權前端 SPA 直接呼叫）。
* **觸發事件 (Trigger)：** 進入登入頁面初次載入驗證碼，或點擊驗證碼圖片觸發重新整理。
* **前置條件 (Preconditions)：**
  * 目標 `appId` 已於 `captchaservice` 註冊且處於啟用狀態。
  * 請求來源符合 CORS 設定（若為跨來源呼叫）。
* **主要成功流程 (Main Flow)：**
  1. 瀏覽器透過 Nginx 公開路徑送出驗證碼產生請求，攜帶 `appId` 與 `scene`（選填，未填時使用該系統預設 `scene`）。
  2. Nginx 執行第一層 IP 速率限制檢查並轉發請求與客戶端真實 IP 至 `captchaservice`。
  3. `captchaservice` 驗證 `appId` 與 `scene` 皆位於合法白名單內。
  4. `captchaservice` 執行應用層雙維度限流檢查（依受信任代理傳遞之真實 Client IP 與 `appId`）。
  5. `captchaservice` 依系統組態之題型（`Alphanumeric` 或 `Math`）使用密碼學安全亂數產生題目與標準答案，並產生 128-bit 隨機不透明 `captchaId`。
  6. `captchaservice` 計算與 `(appId, scene, captchaId)` 綁定之答案單向雜湊，以指定 TTL 寫入 Redis。
  7. `captchaservice` 使用升級版純 C# PNG 引擎繪製含干擾效果之圖片，編碼為 Base64 Data URL，並以 `Cache-Control: no-store` 回傳標準封裝結果。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（`appId` 未註冊／停用或 `scene` 不允許）：** 立即拒絕並回傳 `400 Bad Request` 對應錯誤碼，不繪圖、不寫入快取。
  * **E2（觸發 Nginx 或應用層限流）：** 立即回傳 `429 Too Many Requests`（含 `Retry-After`），不繪圖、不寫入快取。
  * **E3（Redis 連線異常）：** 寫入失敗時記錄錯誤並回傳 `503 Service Unavailable`，不核發無效驗證碼。
* **後置條件 (Postconditions)：** Redis 中存在一筆帶有 TTL 的單次驗證碼答案雜湊記錄；瀏覽器取得 `captchaId` 與 PNG Data URL。

---

### `UC-02`：接入系統後端執行一次性驗證校驗（對應 `REQ-03`）
* **參與者 (Actor)：** 已註冊的內部業務系統後端（例如 `ssoproxy`）。
* **觸發事件 (Trigger)：** 業務系統後端收到使用者提交的表單，需驗證使用者填寫的圖形驗證碼。
* **前置條件 (Preconditions)：**
  * 呼叫端位於內部網路並持有對應 `appId` 的有效 `X-Api-Key`。
* **主要成功流程 (Main Flow)：**
  1. 業務系統後端呼叫 `captchaservice` 內部驗證端點，於 Header 帶入 `X-Api-Key`，Body 帶入 `appId`、`scene`、`captchaId`、`userInput`。
  2. `captchaservice` 以常數時間比對驗證 `X-Api-Key`，並確認該金鑰所屬的 `appId` 與請求中的 `appId` 完全一致且系統為啟用狀態。
  3. `captchaservice` 檢核 `scene` 合法性與 `captchaId` 格式（32 字元小寫 Hex）。
  4. `captchaservice` 以 `(appId, scene, captchaId)` 組合快取鍵，對 Redis 執行原子讀取並刪除（`GETDEL`）。
  5. 若成功取得雜湊值且 `userInput` 非空，依題型規則正規化使用者輸入並計算相同規格雜湊，以常數時間比對（`FixedTimeEquals`）。
  6. 回傳驗證結果（`verified: true` 或 `verified: false`）。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（缺少或無效 API Key）：** 回傳 `401 Unauthorized` 對應錯誤碼，不存取 Redis。
  * **E2（API Key 所屬 `appId` 與請求 `appId` 不符，或系統已停用）：** 回傳 `403 Forbidden` 對應錯誤碼，不存取 Redis（防止跨系統代驗或越權消耗他人驗證碼）。
  * **E3（挑戰不存在、已過期、已消耗或答案錯誤）：** 回傳 `verified: false`（統一失敗結果，不區分「不存在」或「答錯」以免被探測）。
  * **E4（Redis 連線異常）：** 回傳 `503 Service Unavailable`（`GDException`），由呼叫端執行 Fail-Closed 處理。
* **後置條件 (Postconditions)：** 無論驗證通過或失敗，該 `captchaId` 對應的快取資料均已自 Redis 移除，不可再次使用。

---

### `UC-03`：`ssoproxy` 登入頁面整合與提交流程（對應 `REQ-05`）
* **參與者 (Actor)：** 終端使用者（瀏覽器／WebView）、`ssoproxy`、`captchaservice`。
* **觸發事件 (Trigger)：** 未登入使用者存取受保護路由而被導向 `/Home/SsoLogin`。
* **前置條件 (Preconditions)：** `ssoproxy` 已設定 `CaptchaService` 公開路徑、內部 Base URL、逾時時間與 `ApiKey`。
* **主要成功流程 (Main Flow)：**
  1. `ssoproxy` 渲染 `SsoLogin.cshtml` 頁面（不需於後端預先產生驗證碼，降低 SSR 耦合與延遲），將公開產生端點路徑、`appId=ssoproxy`、`scene=login` 透過頁面屬性提供給前端腳本。
  2. 前端 `sso-login.js` 於頁面載入完成及每次點擊圖片時，直接呼叫 Nginx 公開產生端點（`UC-01`），更新圖片與隱藏欄位 `captchaId`。
  3. 使用者填寫帳號、密碼與驗證碼並送出至 `POST /Login/SubmitSsoLogin`（含 AntiForgeryToken）。
  4. `ssoproxy` 後端透過 `ICaptchaService` -> `ICaptchaServiceProxy` 呼叫 `captchaservice` 內部驗證端點（`UC-02`）。
  5. 驗證通過後，`ssoproxy` 接續執行 `ILoginService.AuthenticateAsync`，簽發 SSO Cookie 並導向安全的 `returnUrl`。
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1（前端載入／重整圖片失敗或遭限流）：** 頁面於 `#captchaError` 顯示友善提示（「驗證碼載入失敗，請點擊重試或稍後再試」／限流提示），並保留點擊重試能力。
  * **E2（後端驗證回傳 `verified: false`）：** `SubmitSsoLogin` 寫入 `TempData["ErrorMessage"] = "圖形驗證碼錯誤或已過期，請重新輸入！"` 並導回 `/Home/SsoLogin`。
  * **E3（`captchaservice` 不可達、逾時或回傳 5xx）：** `ssoproxy` 採 **Fail-Closed**，記錄 `[SSO_LOGIN_CAPTCHA_UNAVAILABLE]`，設定 `TempData["ErrorMessage"] = "驗證碼服務暫時無法使用，請稍後再試！"` 並導回 `/Home/SsoLogin`，絕不進入帳密驗證流程。
* **後置條件 (Postconditions)：** 僅驗證碼與帳密皆成功者能取得 SSO Session Token。

---

### `UC-04`：邊界安全與限流防護（對應 `REQ-03`、`REQ-04`）
* **參與者 (Actor)：** 外部未授權客戶端或自動化爬蟲。
* **觸發事件 (Trigger)：** 外部流量高頻呼叫公開產生端點，或嘗試探測內部驗證端點。
* **主要成功流程 (Main Flow)：**
  1. 若外部流量嘗試存取 `/captcha/internal/*`：Nginx 直接回傳 `403 Forbidden`，流量不會進入 `captchaservice`。
  2. 若外部流量高頻存取 `/captcha/api/v1/challenges`：
     * 第一層 Nginx 依連線 IP 觸發 `limit_req` 攔截回傳 `429`。
     * 第二層 `captchaservice` 依受信任代理提供的真實 IP 與 `appId` 進行 Redis 計數檢查，超過視窗配額時回傳 `429` 與 `Retry-After`。
* **後置條件 (Postconditions)：** 保護繪圖 CPU 與 Redis 記憶體不被濫用，且內部驗證介面不受外部直接存取。

---

## 3. 業務流程與狀態轉換 (Business Flow & State Machine)

每個驗證碼挑戰（`Challenge`）的生命週期嚴格單向流轉，任何驗證嘗試（無論成敗）皆直接進入終態：

```mermaid
stateDiagram-v2
    [*] --> Rejected : appId/scene無效 或 觸發限流 (不建檔)
    [*] --> Issued : 產生成功並寫入 Redis (含 TTL)

    Issued --> Expired : 超過 TTL (Redis 自動過期淘汰)
    Issued --> ConsumedSuccess : 內部 /verify 原子 GETDEL 且答案正確
    Issued --> ConsumedFailed : 內部 /verify 原子 GETDEL 且答案錯誤/格式不符

    ConsumedSuccess --> [*] : 後續重送皆視為不存在 (驗證失敗)
    ConsumedFailed --> [*] : 後續重送皆視為不存在 (驗證失敗)
    Expired --> [*] : 後續驗證視為不存在 (驗證失敗)
    Rejected --> [*]
```

---

## 4. 商業規則與資料檢核 (Business Rules)

| 規則編號 | 對應需求 | 規則內容 | 違反時的處理方式 |
| :--- | :--- | :--- | :--- |
| `BR-01` | `REQ-01` | `appId` 必須為已註冊且 `Enabled = true` 的系統識別碼（格式限制小寫英數與連字號/底線，比對時正規化為小寫並去除空白）。 | 拒絕產生或驗證，拋出 `GDException`（無效 AppId）。 |
| `BR-02` | `REQ-01` | `scene` 若未提供則使用該 `appId` 的 `DefaultScene`；提供時必須存在於該 `appId` 的 `AllowedScenes` 清單中。 | 拒絕產生或驗證，拋出 `GDException`（不允許的 Scene）。 |
| `BR-03` | `REQ-02` | `Alphanumeric` 題型使用排除易混淆字元之安全字元集 `23456789ABCDEFGHJKLMNPQRSTUVWXYZ`，長度自動鉗制於 `[4, 8]`；驗證前將 `userInput` 去除前後空白並轉大寫。 | 超界組態自動鉗制；輸入不符視為驗證失敗。 |
| `BR-04` | `REQ-02` | `Math` 題型隨機產生個位數／兩位數安全加減運算（例如 `a + b` 或 `a - b` 且確保 `a >= b`，結果皆為非負整數）；驗證前將 `userInput` 去除前後空白並比對十進位整數字串。 | 非數字或計算錯誤視為驗證失敗。 |
| `BR-05` | `REQ-01`, `REQ-03` | 驗證碼有效秒數（`ExpirySeconds`）自動鉗制於 `[30, 600]`（預設 `180` 秒）；`captchaId` 固定為密碼學安全 16 bytes 隨機值編碼為 32 字元小寫 Hex。 | 格式不合法之 `captchaId` 直接回傳驗證失敗，不執行 Redis 查詢。 |
| `BR-06` | `REQ-03` | 答案不以明文存入快取，必須以 `SHA-256("{appId}:{scene}:{captchaId}:{normalizedAnswer}")` 儲存，同時將 `appId`、`scene` 納入快取鍵與雜湊輸入，杜絕跨系統／跨情境重放。 | 跨系統或跨情境驗證因 Key 不存在或雜湊不符一律失敗。 |
| `BR-07` | `REQ-03` | 驗證流程必須以 Redis 原子 `GETDEL` 讀取並立即刪除快取鍵，確保每個 `captchaId` 無論答對或答錯僅能嘗試驗證一次。 | 二次使用同一 `captchaId` 一律回傳驗證失敗。 |
| `BR-08` | `REQ-03` | 雜湊比對與 API Key 比對皆必須使用時間常數比較（`CryptographicOperations.FixedTimeEquals`），防止時序側通道攻擊（Timing Attack）。 | 比對失敗即拒絕。 |
| `BR-09` | `REQ-03` | 內部 `/verify` 端點強制要求有效 `X-Api-Key`，且該金鑰對應之 `AppId` 必須與 Request Body 的 `appId` 完全相符（防越權驗證或惡意消耗其他系統的挑戰）。 | 缺漏或無效金鑰回傳 `401`；金鑰與 `appId` 不符或停用回傳 `403`。 |
| `BR-10` | `REQ-04` | 公開產生端點受雙層限流保護：Nginx 依連線 IP 限流 + 應用層依真實客戶端 IP 與 `appId` 於固定／滑動時間視窗限流；僅當來源為受信任代理網段時才採信 `X-Forwarded-For`。 | 超過配額回傳 `429 Too Many Requests` 並附帶 `Retry-After` 秒數，跳過繪圖與寫入挑戰。 |
| `BR-11` | `REQ-04` | 公開端點 CORS 僅放行設定之合法 `AllowedOrigins`（支援各 `appId` 合併白名單），不開放任意 `*` 搭配認證標頭。 | 非白名單 Origin 不回傳 `Access-Control-Allow-Origin` 標頭。 |
| `BR-12` | `REQ-03`, `REQ-05` | 驗證碼服務本身遇 Redis 異常，或 `ssoproxy` 呼叫驗證碼服務遇網路失敗／逾時／非預期狀態碼時，一律採 **Fail-Closed**，禁止放行登入。 | 拋出 `GDException`，拒絕登入並顯示「驗證碼服務暫時無法使用，請稍後再試！」。 |

---

## 5. 權限與資安分析 (Security & Authorization Matrix)

| 操作項目 | 網路邊界 | 認證 / 授權方式 | 授權檢核點 | PII / 敏感資料遮罩與稽核需求 |
| :--- | :--- | :--- | :--- | :--- |
| 產生圖形驗證碼（公開端點） | 經 Nginx 對外公開 | 匿名 + CORS + 雙層限流（IP & AppId） | `AppId` 白名單 + `Scene` 白名單 + Rate Limit | **禁止記錄驗證碼明文答案**；記錄 `appId`、`scene`、`captchaId`、`clientIp`、`challengeType`、`execTime`。 |
| 驗證圖形驗證碼（內部端點） | 僅內部網路（Nginx 顯式阻斷外部存取） | `X-Api-Key` Header（常數時間比對） | `ApiKey` 有效性 + `ApiKey -> AppId` 一致性 + `Scene` 白名單 | **禁止記錄 `X-Api-Key` 明文**（日誌遮罩為 `"[REDACTED]"`）；**禁止記錄答案雜湊與明文**；記錄 `appId`、`scene`、`captchaId`、`verified` 結果。 |
| 健康檢查 (`/health`) | 僅內部網路 / Docker Healthcheck | 無（僅回傳狀態，不含敏感設定或連線資訊） | Nginx 不對外轉發 `/captcha/health` | 不記錄或僅低頻 Trace 記錄，避免洗版。 |
| `ssoproxy` 提交登入 (`/Login/SubmitSsoLogin`) | 經 Nginx 對外公開 | AntiForgeryToken + 伺服器端呼叫內部 `/verify` | 驗證碼通過後才執行帳密驗證 | 密碼依既有規範遮罩 `"[REDACTED]"`；驗證碼輸入錯誤僅記失敗事件與 `captchaId`。 |

---

## 6. 非功能需求 (Non-Functional Requirements)

| 編號 | 類別 | 具體要求 |
| :--- | :--- | :--- |
| `NFR-01` | 效能與併發 | 單次驗證碼產生（含 PNG 繪製與 Redis 寫入）P95 耗時 `< 100ms`（純 C# 繪圖目標 `< 15ms`）；驗證請求 P95 `< 30ms`。Redis 操作僅限 O(1) 指令（`SET`、`GETDEL`、限流 Lua 腳本），嚴禁 `KEYS *` 或全表掃描。 |
| `NFR-02` | 可用性與彈性容錯 | `captchaservice` 採完全無狀態設計，支援 Active-Active 多節點水平擴展；連線 Redis Sentinel 具備主從自動故障切換能力；`ssoproxy` 呼叫內部驗證 API 須設定合理逾時（如 3 秒）與有限度重試（僅針對連線/暫時性錯誤，且須注意非冪等 `GETDEL` 不可在已送達並處理後盲目重試，故對 `/verify` 預設不自動重試或僅短逾時 Fail-Closed）。 |
| `NFR-03` | 可觀測性與稽核 | 全服務遵循 `DESIGN.md` 規範：使用 `gd.Util.Profiler` 記錄方法進出與執行耗時，使用 NLog 輸出單行結構化日誌並統一採 `[CAPTCHA_*]` 前綴，便於 Filebeat/ELK 過濾告警。 |
| `NFR-04` | 部署相容性與授權安全 | 基礎映像檔與專案一致採用 `mcr.microsoft.com/dotnet/aspnet:10.0-alpine`，以非 root（`$APP_UID`）運行；繪圖核心零第三方商業授權套件與零系統字型／C++ 原生庫相依，支援離線／氣隙環境建置。 |
| `NFR-05` | 擴充性與隔離性 | 新增接入系統僅需於組態檔與環境變數新增一筆 `AppId` 設定即可啟用，無需修改程式碼或資料庫 Schema。 |
