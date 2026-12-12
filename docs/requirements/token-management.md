# Token 管理功能需求文件 (Requirements / PRD)

> **Feature Slug：** `token-management`  
> **版本 / 日期：** `v1.1` / `2026-12-12`（拆分自 `2026-11-29-token-management-design.md`）  
> **影響模組：** `ssoproxy`、`ssoproxymgr`  
> **狀態：** `已實作 (Implemented)`  
> **關聯文件：**
> - SA：[../sa/token-management-sa.md](../sa/token-management-sa.md)
> - SD：[../sd/token-management-sd.md](../sd/token-management-sd.md)
> - 測試案例：[../testing/token-management-test-cases.md](../testing/token-management-test-cases.md)
> - 原始合併規格：[../superpowers/specs/2026-11-29-token-management-design.md](../superpowers/specs/2026-11-29-token-management-design.md)

---

## 1. 背景與問題陳述 (Background & Problem)

當特定使用者（`idno`）帳號異常、疑似憑證外洩或需立即中止系統存取權限時，管理員無法僅等待既有 Token 自然過期。因此必須在 `ssoproxymgr` 後台提供「Token 管理」功能，讓管理員能快速檢視目前線上的 `idno` 清單、搜尋特定 `idno`，並一鍵強制讓該 `idno` 的所有或單筆有效 Token 立即過期失效，使所有 `ssoproxy` 節點即時拒絕該憑證。

---

## 2. 目標、非目標與反目標 (Goals, Non-Goals & Anti-Goals)

### 目標 (Goals)
* 提供「Token 管理」頁面，預設列出目前 Redis 中仍有有效 Token 的所有線上 `idno`，每頁顯示 **100 筆**並支援分頁與重新整理。
* 支援依 `idno` 關鍵字查詢篩選（不區分大小寫的部分比對與精準比對）。
* 支援針對單一 `idno` 一鍵「強制過期」（撤銷該 `idno` 底下全部有效 Token）。
* 支援檢視單一 `idno` 底下有效 Token 明細（含遮罩摘要、簽發時間、到期時間與剩餘秒數）以及單筆 Token 強制過期（支援同一帳號多裝置登入情境）。
* 撤銷操作透過既有共用 Redis Sentinel 集區即時生效於所有 Active-Active `ssoproxy` 節點，無須重啟服務。

### 非目標 (Non-Goals / Out of Scope)
* 不在此階段新增資料庫稽核資料表（Audit Table），撤銷操作以現有結構化日誌（NLog + `gd.Util.Profiler`）留存紀錄。
* 不於 `ssoproxymgr` 提供人工簽發（Create / Mint）使用者 Token 的功能。
* 不變更既有 `ssoproxy` 的 JWE 加密格式與 `Authorization` / `sso_token` Cookie 驗證流程。
* 上線前已簽發但尚未納入索引的既有舊 Token，不額外建立驗證期黑名單表，於 TTL（30 分鐘）到期後自然淘汰。

### 反目標 / 紅線限制 (Anti-Goals)
* **不可使用全庫 Redis `KEYS *` 掃描**：避免高併發環境阻塞 Redis 主執行緒。
* **不可讓 `ssoproxymgr` 直接連線 Redis**：必須維持 `ssoproxymgr` 透過 `SsoproxyApiBaseUrl` + Bearer Token 呼叫 `ssoproxy` 管理 API 的架構邊界。
* **不可破壞既有 API 呼叫端相容性**：`ITokenService.AddTokenAsync(token, userJson, expiry)` 與 `RemoveTokenAsync(token)` 必須維持向後相容。
* **不可在 UI 誤踢自己卻無警示**：當管理員欲強制過期的 `idno` 為目前登入 `ssoproxymgr` 的帳號時，確認對話框必須明確警告將同時使目前管理連線憑證失效。
* **不可將完整原始 JWE Token 暴露於管理頁面**：明細僅顯示遮罩摘要與雜湊識別碼（`TokenId`），避免管理後台成為憑證外洩面。

---

## 3. 使用者角色與情境 (Personas & User Stories)

| 編號 | 角色 (Actor) | User Story（身為...我想要...以便...） | 優先級 |
| :--- | :--- | :--- | :--- |
| `REQ-01` | 系統管理員 | 身為系統管理員，我想要在「Token 管理」頁面檢視目前所有線上 `idno` 分頁清單，以便掌握系統目前的活躍連線狀態。 | P0 |
| `REQ-02` | 系統管理員 | 身為系統管理員，我想要輸入 `idno` 關鍵字查詢特定使用者，以便在大量線上使用者中快速定位目標帳號。 | P0 |
| `REQ-03` | 系統管理員 | 身為系統管理員，我想要一鍵將指定 `idno` 的所有有效 Token 強制過期，以便在帳號異常或憑證外洩時立即阻斷存取。 | P0 |
| `REQ-04` | 系統管理員 | 身為系統管理員，我想要檢視單一 `idno` 的有效 Token 明細並撤銷單筆 Token，以便在多裝置登入情境下只中止可疑連線。 | P1 |
| `REQ-05` | 系統管理員 | 身為系統管理員，我想要在誤選自己目前登入的 `idno` 時看到醒目警告，以便避免無意間將自己登出後台。 | P1 |

---

## 4. 功能需求明細 (Functional Requirements)

### `REQ-01`：線上 `idno` 分頁列表
* **需求說明：** 進入 `ssoproxymgr` 側邊欄「Token 管理」頁面時，預設載入第 1 頁、每頁 100 筆的線上 `idno` 清單，依最近活躍／最晚到期時間由新到舊排序。
* **顯示欄位：** `IDNO`（若為當前登入帳號加註標記）、有效 Token 數、最近登入時間、最晚到期時間、剩餘時間、操作按鈕（檢視、強制過期）。
* **分頁與更新：** 支援上一頁／下一頁切換、顯示總筆數與頁數，並提供「重新整理」按鈕。

### `REQ-02`：依 `idno` 關鍵字查詢
* **需求說明：** 於列表上方提供 `idno` 查詢輸入框、「查詢」與「清除」按鈕。
* **比對方式：** 不區分大小寫的部分比對（包含完整 `idno` 或前綴皆可命中），查詢後自動重置回第 1 頁。

### `REQ-03`：強制過期指定 `idno` 全部 Token
* **需求說明：** 點擊列表列的「強制過期」按鈕後彈出二次確認對話框，顯示目標 `idno` 與目前有效 Token 數。
* **預期結果：** 確認送出後立即撤銷該 `idno` 於 Redis 的所有有效 Token 並清除索引，畫面顯示實際撤銷筆數並自動重新整理清單；之後任何 `ssoproxy` 節點收到該憑證皆即時驗證失敗。

### `REQ-04`：檢視 Token 明細與單筆強制過期
* **需求說明：** 點擊列表列的「檢視」按鈕開啟明細 Modal，列出該 `idno` 底下所有有效 Token 的遮罩摘要、簽發時間、到期時間與剩餘秒數。
* **預期結果：** 可針對單筆 Token 執行「單筆強制過期」（或於 Modal 內執行「全部強制過期」）；撤銷後若該 `idno` 尚有其他有效 Token 則保留於線上清單，若為最後一筆則同步自線上清單移除。

### `REQ-05`：自我撤銷風險提醒
* **需求說明：** 當目標 `idno` 與目前登入 `ssoproxymgr` 的管理員帳號一致時，於確認對話框顯示醒目紅色警告：「將同時使您目前的管理連線憑證失效」。

---

## 5. 驗收標準 (Acceptance Criteria)

| 編號 | 對應需求 | 驗收條件 (Given / When / Then) |
| :--- | :--- | :--- |
| `AC-01` | `REQ-01` | **Given** Redis 中有超過 100 個線上 `idno`，**When** 管理員開啟「Token 管理」頁面，**Then** 預設顯示第 1 頁共 100 筆，並正確回傳總筆數、總頁數與分頁導覽。 |
| `AC-02` | `REQ-01` | **Given** 某 `idno` 的所有 Token 已自然過期，**When** 查詢線上 `idno` 清單，**Then** 系統自動清理過期索引且該 `idno` 不再出現於清單中。 |
| `AC-03` | `REQ-02` | **Given** 線上有多個不同 `idno`（含大小寫混合），**When** 輸入部分或完整 `idno` 關鍵字查詢，**Then** 僅回傳符合不區分大小寫包含比對的 `idno` 清單。 |
| `AC-04` | `REQ-03` | **Given** 某 `idno` 同時擁有 2 筆有效 Token，**When** 管理員確認「強制過期」，**Then** 兩筆 Token 與相關索引全數刪除，回傳撤銷筆數為 2，且既有 Token 呼叫驗證立刻失效。 |
| `AC-05` | `REQ-04` | **Given** 某 `idno` 擁有 2 筆有效 Token，**When** 管理員撤銷其中 1 筆，**Then** 僅該筆失效，另一筆維持有效且該 `idno` 仍保留在線上清單；當最後 1 筆亦撤銷後，該 `idno` 自線上清單消失。 |
| `AC-06` | `REQ-04` | **Given** 管理員開啟 Token 明細 Modal，**When** 檢視或撤銷單筆 Token，**Then** 畫面與 API 僅顯示遮罩摘要並以 `TokenId` 識別，不暴露明文 JWE Token。 |
| `AC-07` | `REQ-05` | **Given** 管理員登入帳號為 `admin`，**When** 點擊 `admin` 列的「強制過期」，**Then** 確認對話框顯示紅色警告提示將同時失效目前連線憑證。 |

---

## 6. 相依性與既有決策紀錄 (Dependencies & Decisions)

* **外部相依：** 依賴既有 Redis Sentinel 集區及 `ssoproxymgr` 登入後儲存的 `SsoproxyAccessToken` Bearer Token。
* **已確認產品預設值：**
  - [x] 分頁預設 `100` 筆，後端上限 `200` 筆。
  - [x] `idno` 查詢採不區分大小寫之子字串篩選。
  - [x] 同時提供整帳號撤銷與單筆明細撤銷。
  - [x] 舊 Token 採 30 分鐘 TTL 自然淘汰，不額外增加驗證期 Redis 查詢。
