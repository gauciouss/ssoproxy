# Token 管理系統設計文件 (System Design, SD)

> **Feature Slug：** `token-management`  
> **版本 / 日期：** `v1.1` / `2026-12-12`（拆分自 `2026-11-29-token-management-design.md` 並對齊現行實作）  
> **狀態：** `已實作 (Implemented)`  
> **對應文件：**
> - 需求：[../requirements/token-management.md](../requirements/token-management.md)
> - SA：[../sa/token-management-sa.md](../sa/token-management-sa.md)
> - 測試案例：[../testing/token-management-test-cases.md](../testing/token-management-test-cases.md)
> - 專案架構規範：[../../DESIGN.md](../../DESIGN.md) / [../../CODING_GUIDELINE.md](../../CODING_GUIDELINE.md)

---

## 1. 設計方案選擇與取捨 (Design Decision)

| 方案 | 做法摘要 | 優缺點與取捨 | 結論 |
| :--- | :--- | :--- | :--- |
| **方案 A** | `ssoproxy` 在 Redis 維護 `idno` 反向索引並擴充 `MgrController` 管理 API；`ssoproxymgr` 透過 `SsoproxyApiBaseUrl` + Bearer Token 呼叫 API。 | 維持 `ssoproxymgr` 不直連 Redis 的乾淨架構邊界、免改 `docker-compose.yml` 連線設定；支援列出線上 `idno`、分頁、查詢與多裝置明細。僅上線前已發出的舊 Token 會於 30 分鐘 TTL 後自然淘汰。 | **選用** |
| 方案 B | `ssoproxy` 維護索引，但 `ssoproxymgr` 引入 `StackExchange.Redis` 直接讀寫 Redis。 | 即使 `ssoproxy` 無回應仍可操作，但兩專案高度耦合 Redis Key 與帳密，且須異動相依與部署設定。 | 捨棄 |
| 方案 C | 不建索引，改寫 `revoked_at` 時間戳黑名單於驗證時比對。 | 可涵蓋舊 Token，但無法列出線上 `idno` 清單與剩餘 TTL，且每次請求驗證多一次 Redis 讀取。 | 捨棄 |

> **安全強化補充（實作版對齊）：** 為避免原始 JWE Token 出現於 Redis Key、Set 成員、API 回應或前端畫面，系統將每筆 Token 以 `SHA-256` 雜湊計算為 64 字元小寫 Hex 的 `tokenId`（`TokenService.ComputeTokenId(token)`），所有儲存鍵值與撤銷索引均改以 `tokenId` 運作，前端明細僅呈現遮罩摘要 `MaskedToken` 與 `TokenId`。

---

## 2. 模組架構與受影響檔案 (Component & File Layout)

遵循 `Controller -> Service -> Repository` 與自動 DI 慣例（`I{ClassName}`）：

| 專案 / 模組 | 檔案路徑 | 異動類型 | 職責說明 |
| :--- | :--- | :--- | :--- |
| `ssoproxy` | `ssoproxy/Repository/Redis/IRedisDatabase.cs` | 修改 | 擴充 TTL、Set、Sorted Set 操作介面 |
| `ssoproxy` | `ssoproxy/Repository/Redis/RedisDatabase.cs` | 修改 | 實作 StackExchange.Redis TTL / Set / Sorted Set 方法 |
| `ssoproxy` | `ssoproxy/Models/TokenManagementModels.cs` | 新增 | 定義查詢分頁、帳號摘要、Token 明細與撤銷請求/回應 DTO |
| `ssoproxy` | `ssoproxy/Services/Auth/ITokenService.cs` | 修改 | 擴充 `GetOnlineIdnosAsync`、`RevokeTokensByIdnoAsync`、`RevokeSingleTokenAsync` |
| `ssoproxy` | `ssoproxy/Services/Auth/TokenService.cs` | 修改 | 實作 `tokenId` 雜湊儲存、索引同步維護、過期惰性清理與撤銷邏輯 |
| `ssoproxy` | `ssoproxy/Controllers/MgrController.cs` | 修改 | 新增 `/api/Mgr/tokens`、`/api/Mgr/tokens/revoke-idno`、`/api/Mgr/tokens/revoke-token` |
| `ssoproxymgr` | `ssoproxymgr/Models/TokenManagementModels.cs` | 新增 | BFF 與 View 使用之 Token 管理模型 |
| `ssoproxymgr` | `ssoproxymgr/Services/TokenManagerService.cs` | 新增 | 透過 `IHttpClientFactory` 攜帶 `SsoproxyAccessToken` 呼叫 `ssoproxy` 管理 API |
| `ssoproxymgr` | `ssoproxymgr/Controllers/TokenApiController.cs` | 新增 | 提供受 `[Authorize]` 保護的 `/api/tokens*` BFF 端點與 HTTP 狀態映射 |
| `ssoproxymgr` | `ssoproxymgr/Controllers/TokenController.cs` | 新增 | 提供 MVC 頁面路由 `GET /Token` |
| `ssoproxymgr` | `ssoproxymgr/Views/Token/Index.cshtml` | 新增 | Purple Admin 風格線上清單、搜尋、分頁、明細 Modal 與自我撤銷警示 |
| `ssoproxymgr` | `ssoproxymgr/Views/Shared/_Layout.cshtml` | 修改 | 側邊欄新增「Token 管理」選單（位於「站停業種設定」下方） |

---

## 3. 資料模型與儲存設計 (Data & Cache Design)

### 3.1 資料庫 Schema（SQL Server）
無（本功能不新增 SQL 資料表，撤銷稽核由結構化日誌留存）。

### 3.2 Redis Key 設計（遵循 `CODING_GUIDELINE.md` 命名規範）

`tokenId = lowercase(hex(SHA256(token.Trim())))`（固定 64 字元）

| 編號 | Key Pattern | Data Type | TTL | Value 格式與清理策略 |
| :--- | :--- | :--- | :--- | :--- |
| `DATA-01` | `ssoproxy:token:{tokenId}` | String | `expiry ?? 30m` | 使用者 Session JSON（`userJson`）；驗證與撤銷之主要狀態來源。 |
| `DATA-02` | `ssoproxy:token:meta:{tokenId}` | String | 與 `DATA-01` 一致 | JSON `TokenIndexMetadata`（`Idno`、`MaskedToken`、`IssuedAtUtc`、`ExpiresAtUtc`）；刪除 Token 或惰性偵測過期時同步移除。 |
| `DATA-03` | `ssoproxy:tokens:idno:{idno}` | Set | 寫入時延長至 ≥ 新 Token TTL | 成員為該 `idno` 底下所有有效 `tokenId`；查詢時惰性移除已過期成員，集合歸零時刪除整個 Key。 |
| `DATA-04` | `ssoproxy:tokens:active_idnos` | Sorted Set | 無（主動 + 惰性清理） | Member 為 `{idno}`，Score 為該 `idno` 目前最晚到期 Unix Timestamp（秒）；查詢前先執行 `ZREMRANGEBYSCORE -inf nowUnix` 清理過期帳號。 |

### 3.3 `IRedisDatabase` 擴充介面

```csharp
Task<TimeSpan?> GetTimeToLiveAsync(string key);
Task SetAddAsync(string key, string value, TimeSpan? expiry = null);
Task<bool> SetRemoveAsync(string key, string value);
Task<string[]> SetMembersAsync(string key);
Task SortedSetAddAsync(string key, string member, double score);
Task<bool> SortedSetRemoveAsync(string key, string member);
Task<long> SortedSetRemoveRangeByScoreAsync(string key, double start, double stop);
Task<string[]> SortedSetRangeByScoreDescendingAsync(string key, double minScore = double.NegativeInfinity, double maxScore = double.PositiveInfinity);
```

### 3.4 `TokenService` 維護規則
* **`AddTokenAsync(token, userJson, expiry)`**：
  1. 計算 `tokenId`，寫入 `DATA-01`（`ssoproxy:token:{tokenId}`）。
  2. 以既有的 JWE 解密能力呼叫 `TryReadTokenMetadata` 萃取 `sub`（`idno`）、`iat`、`exp`。
  3. 寫入 `DATA-02`（Metadata）、將 `tokenId` 加入 `DATA-03`（並延長 Set TTL）、更新 `DATA-04`（Score 取最大值，避免短效 Token 覆蓋長效 Token）。
* **`RemoveTokenAsync(token)`**：
  1. 計算 `tokenId`，刪除 `DATA-01` 與 `DATA-02`。
  2. 萃取 `idno` 後呼叫 `CleanupIdnoIndexAfterTokenRemovalAsync` 自 `DATA-03` 移除成員；若仍有存活 Token 則以最大剩餘到期時間更新 `DATA-04` Score，否則刪除 `DATA-03` 並自 `DATA-04` 移除 `{idno}`。
* **`GetOnlineIdnosAsync(idnoKeyword, page = 1, pageSize = 100)`**：
  1. 夾限 `page >= 1`、`1 <= pageSize <= 200`。
  2. 呼叫 `SortedSetRemoveRangeByScoreAsync` 清理已到期 `idno`，並以 `SortedSetRangeByScoreDescendingAsync` 依活躍度排序取出。
  3. 套用 `OrdinalIgnoreCase` 子字串篩選、惰性檢核與清理過期 Token，計算 `ActiveTokenCount`、`LatestIssuedAtUtc`、`LatestExpiresAtUtc`、`MaxRemainingSeconds` 與 `Tokens`（`ActiveTokenDetail`），回傳 `OnlineTokenPageResult`。
* **`RevokeTokensByIdnoAsync(idno)`**：讀取 `DATA-03` 所有 `tokenId`，逐筆刪除 `DATA-01` 與 `DATA-02`，最後刪除 `DATA-03` 並自 `DATA-04` 移除 `{idno}`，回傳 `RevokeIdnoTokensResult`。
* **`RevokeSingleTokenAsync(tokenOrTokenId)`**：支援傳入 64 碼 Hex `tokenId` 或完整 JWE Token（自動轉 `tokenId`）；透過 `DATA-02` 或 JWE 解析反查 `idno`，刪除 `DATA-01` 與 `DATA-02` 並更新／清理 `DATA-03` 與 `DATA-04`，回傳 `RevokeSingleTokenResult`。

---

## 4. API 契約設計 (API Contracts)

### 4.1 `ssoproxy` 管理端點（`MgrController`, Route: `/api/Mgr`）

皆受 `GlobalDefenseMiddleware` 保護，需帶 `Authorization: Bearer <SsoproxyAccessToken>`；撤銷端點統一採 `POST` JSON Body 以避免 URL 長度限制與 `SecurityFilterMiddleware` 誤判。

#### `API-01`：`GET /api/Mgr/tokens`（對應 `UC-01`）
* **Query Parameters：** `idno`（選填，關鍵字）、`page`（預設 `1`）、`pageSize`（預設 `100`，上限 `200`）
* **Response（`ResponseEntity`）：**
  ```json
  {
    "code": "00-000",
    "message": "Success",
    "body": {
      "page": 1,
      "pageSize": 100,
      "totalCount": 245,
      "totalPages": 3,
      "items": [
        {
          "idno": "Y789000130",
          "activeTokenCount": 2,
          "latestIssuedAtUtc": "2026-12-12T02:10:05Z",
          "latestExpiresAtUtc": "2026-12-12T02:40:05Z",
          "maxRemainingSeconds": 1452,
          "tokens": [
            {
              "tokenId": "a1b2c3...64hex",
              "maskedToken": "a1b2c3d4...90ef12",
              "issuedAtUtc": "2026-12-12T02:10:05Z",
              "expiresAtUtc": "2026-12-12T02:40:05Z",
              "remainingSeconds": 1452
            }
          ]
        }
      ]
    }
  }
  ```

#### `API-02`：`POST /api/Mgr/tokens/revoke-idno`（對應 `UC-02`）
* **Request Body (`RevokeIdnoRequest`)：** `{ "idno": "Y789000130" }`
* **Response Body (`RevokeIdnoTokensResult`)：** `{ "idno": "Y789000130", "revokedCount": 2, "revokedAtUtc": "2026-12-12T02:15:00Z" }`

#### `API-03`：`POST /api/Mgr/tokens/revoke-token`（對應 `UC-03`）
* **Request Body (`RevokeTokenRequest`)：** `{ "tokenId": "a1b2c3...64hex" }`（亦向後相容 `{ "token": "eyJ..." }`，若兩者並存優先取 `tokenId`）
* **Response Body (`RevokeSingleTokenResult`)：** `{ "revoked": true, "revokedAtUtc": "2026-12-12T02:15:10Z" }`

### 4.2 `ssoproxymgr` 頁面與 BFF 端點

| 編號 | 端點 | 認證 | 對應下游 API |
| :--- | :--- | :--- | :--- |
| `API-04` | `GET /Token` (`TokenController`) | `[Authorize]` | 渲染 `Views/Token/Index.cshtml` |
| `API-05` | `GET /api/tokens?idno={kw}&page=1&pageSize=100` (`TokenApiController`) | `[Authorize]` | `API-01` (`GET /api/Mgr/tokens`) |
| `API-06` | `POST /api/tokens/revoke-idno` / `POST /api/tokens/revoke-token` (`TokenApiController`) | `[Authorize]` | `API-02` / `API-03` |

### 4.3 畫面配置草圖 (`ssoproxymgr/Views/Token/Index.cshtml`)

沿用既有 Purple Admin 風格（與「站停業種設定」、「公告欄管理」一致）：

```text
+----------------------------------------------------------------------------------+
| [Icon] Token 管理                                            [重新整理]          |
+----------------------------------------------------------------------------------+
| 狀態提示訊息區                     [輸入 IDNO 查詢...        ] [查詢] [清除]     |
+----------------------------------------------------------------------------------+
| 線上 IDNO 清單  (共 245 筆 / 每頁 100 筆)                                        |
+----------------------------------------------------------------------------------+
| IDNO         | 有效 Token 數 | 最近登入時間 | 最晚到期時間 | 剩餘時間 | 操作     |
+--------------+---------------+--------------+--------------+----------+----------+
| Y789000130   |       2       | 22:10:05     | 22:40:05     | 24分12秒 | [檢視]   |
|              |               |              |              |          | [強制過期]|
| admin (目前) |       1       | 22:05:00     | 22:35:00     | 19分07秒 | [檢視]   |
|              |               |              |              |          | [強制過期]|
+----------------------------------------------------------------------------------+
| 顯示第 1 - 100 筆，共 245 筆               [上一頁]  第 1 / 3 頁  [下一頁]       |
+----------------------------------------------------------------------------------+
```

---

## 5. 關鍵時序圖 (Sequence Diagram)

### `SEQ-01`：查詢與強制過期流程

```mermaid
sequenceDiagram
    participant Admin as 管理員瀏覽器
    participant BFF as ssoproxymgr (TokenApiController / TokenManagerService)
    participant Mgr as ssoproxy (MgrController)
    participant Svc as TokenService
    participant Redis as Redis Sentinel

    Admin->>BFF: GET /api/tokens?idno=Y789&page=1&pageSize=100
    BFF->>Mgr: GET /api/Mgr/tokens (Authorization: Bearer SsoproxyAccessToken)
    Mgr->>Svc: GetOnlineIdnosAsync("Y789", 1, 100)
    Svc->>Redis: ZREMRANGEBYSCORE active_idnos -inf nowUnix
    Svc->>Redis: ZREVRANGEBYSCORE active_idnos +inf -inf
    Svc->>Redis: SMEMBERS idno:{idno} + TTL / GET meta:{tokenId}
    Redis-->>Svc: 有效 Token 摘要 (惰性清理已過期成員)
    Svc-->>Mgr: OnlineTokenPageResult
    Mgr-->>BFF: ResponseEntity (00-000)
    BFF-->>Admin: 200 OK (OnlineTokenPageResult)

    Admin->>BFF: POST /api/tokens/revoke-idno { idno }
    BFF->>Mgr: POST /api/Mgr/tokens/revoke-idno
    Mgr->>Svc: RevokeTokensByIdnoAsync(idno)
    Svc->>Redis: SMEMBERS idno:{idno}
    loop 每個 tokenId
        Svc->>Redis: DEL ssoproxy:token:{tokenId} & meta:{tokenId}
    end
    Svc->>Redis: DEL ssoproxy:tokens:idno:{idno} & ZREM active_idnos {idno}
    Svc-->>Mgr: RevokeIdnoTokensResult
    Mgr-->>BFF: ResponseEntity (00-000)
    BFF-->>Admin: 200 OK (更新列表)
```

---

## 6. 例外處理、錯誤碼與日誌規範 (Errors & Observability)

* **例外拋出**：全面使用 `gd.Core.GDException` + `GDExCode`。
* **BFF 錯誤映射（`TokenApiController.MapErrorResult`）**：

| 編號 | `GDExCode` | BFF HTTP Status | 觸發條件 | 日誌等級 |
| :--- | :--- | :--- | :--- | :--- |
| `ERR-01` | `GDExCode.InvalidInput` / `BadRequest` | `400 Bad Request` | `idno` 為空，或 `tokenId` 與 `token` 同時為空 | `Warn` |
| `ERR-02` | `GDExCode.Unauthorized` | `401 Unauthorized` | `SsoproxyAccessToken` 缺失、過期或遭撤銷 | `Warn` |
| `ERR-03` | `GDExCode.ServiceUnavailable` / `Timeout` | `503 Service Unavailable` | 呼叫 `ssoproxy` 逾時或連線異常 | `Error` |
| `ERR-04` | `GDExCode.InternalServerError` / `UnknownError` | `500 Internal Server Error` | 非預期系統例外（`MgrController` / `TokenApiController` 兜底） | `Error` |

* **可觀測性規範**：
  * `MgrController`、`TokenService`、`TokenApiController` 與 `TokenManagerService` 均使用 `gd.Util.Profiler`（`StartLog` / `StopLog`）記錄耗時與執行摘要。
  * Log 參數只記錄 `idno` 或雜湊後的 `tokenId`，**嚴禁記錄明文 JWE Token 或 `Jwe:Secret`**。

---

## 7. 設定變更與部署注意事項 (Configuration & Rollout)

* **無須修改 `docker-compose.yml` 網路與 Redis 連線設定**：`ssoproxymgr` 沿用既有 `SsoproxyApiBaseUrl` 呼叫 `ssoproxy`。
* **無縫升級特性**：既有未建索引之舊 Token 不影響驗證流程，並於 30 分鐘 TTL 後自然淘汰；新簽發 Token 立即納入反向索引。
* **回滾策略**：若需回滾版本，舊版 `ssoproxy` 忽略 `ssoproxy:tokens:*` 索引鍵不影響既定功能，索引鍵亦可安全刪除或待 TTL 自然過期。
