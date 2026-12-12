# Token 管理功能設計文件 (Token Management Design)

> **日期：** 2026-11-29  
> **範圍：** `ssoproxy`（Redis 索引與管理 API）＋ `ssoproxymgr`（管理頁面與 BFF API）  
> **狀態：** 待確認核准

---

## 1. 背景與核心目的 (Intent & Why)

當特定使用者（`idno`）帳號異常、疑似憑證外洩或需立即中止存取權限時，管理員必須能在 `ssoproxymgr` 後台快速檢視目前線上的 `idno` 清單、搜尋指定 `idno`，並一鍵強制讓該 `idno` 的有效 Token 立即過期失效，使所有 `ssoproxy` 節點即時拒絕該憑證。

---

## 2. 目標、非目標與反目標 (Goals, Non-Goals & Anti-Goals)

### 目標 (Goals)
1. **線上 `idno` 列表（預設畫面）**：進入「Token 管理」頁面時，預設列出目前 Redis 中仍有有效 Token 的所有線上 `idno`，每頁顯示 **100 筆**，支援分頁切換與重新整理。
2. **依 `idno` 查詢**：支援輸入 `idno` 關鍵字進行查詢篩選（不區分大小寫的部分比對／精準比對）。
3. **強制過期（撤銷）**：
   * 列表每列提供「**強制過期**」按鈕，二次確認後立即刪除該 `idno` 在 Redis 中的所有有效 Token 並清理索引。
   * 提供檢視單一 `idno` 底下有效 Token 明細（含剩餘有效時間 TTL 與簽發／到期時間）與單筆 Token 撤銷功能（支援同一 `idno` 多裝置登入情境）。
4. **多節點即時生效**：透過既有的共用 Redis Sentinel 集區刪除 Token，所有 Active-Active `ssoproxy` 節點無須重啟即刻生效。
5. **架構邊界一致**：維持 `ssoproxymgr` 透過 `SsoproxyApiBaseUrl` + Bearer Token 呼叫 `ssoproxy` 管理 API 的既有模式，不讓 `ssoproxymgr` 直接連線 Redis。

### 非目標 (Non-Goals)
* 不在此階段新增資料庫稽核資料表（Audit Table），撤銷動作以現有結構化日誌（NLog + `gd.Util.Profiler`）留存完整紀錄。
* 不實作於 `ssoproxymgr` 端人工簽發（Create/Mint）使用者 Token 的功能。
* 不變更現有 `ssoproxy` 既有的 JWE 加密格式與 `Authorization` / `sso_token` Cookie 驗證流程。

### 反目標 (Anti-Goals)
* **不可使用全庫 Redis `KEYS *` 掃描**：避免在高併發環境阻塞 Redis 主執行緒。
* **不可破壞既有 API 呼叫端相容性**：`ITokenService.AddTokenAsync(token, userJson, expiry)` 與 `RemoveTokenAsync(token)` 必須維持向後相容，既有單元測試與 `LoginService` / `AuthController` 無須大幅改寫。
* **不可在 UI 直接誤踢自己而無提醒**：若管理員選取的 `idno` 與目前登入 `ssoproxymgr` 的帳號相同，確認對話框需特別醒目提示「將同時使您目前的管理連線憑證失效」。

---

## 3. 實作方案比較與決策 (Approaches)

| 方案 | 做法摘要 | 取捨與評估 |
| :--- | :--- | :--- |
| **方案 A（已選用）** | `ssoproxy` 在 Redis 維護 `idno` 反向索引並擴充 `MgrController` 管理 API；`ssoproxymgr` 透過 `SsoproxyApiBaseUrl` 呼叫 API。 | 維持 `ssoproxymgr` 不直連 Redis 的乾淨邊界、免改 `docker-compose.yml` 連線設定；支援列出所有線上 `idno`、分頁、查詢與多裝置明細。僅上線前已發出的舊 Token（未建索引）會等 30 分鐘自然過期。 |
| 方案 B | `ssoproxy` 維護索引，但 `ssoproxymgr` 引入 `StackExchange.Redis` 直接讀寫 Redis。 | 即使 `ssoproxy` 無回應仍可操作，但兩專案高度耦合 Redis Key 與帳密，且須異動專案相依與部署設定。 |
| 方案 C | 不建索引，改寫 `revoked_at` 時間戳黑名單於驗證時比對。 | 可涵蓋舊 Token，但無法列出線上 `idno` 清單與剩餘 TTL，且每次請求驗證多一次 Redis 讀取。 |

---

## 4. 技術架構與資料設計

### 4.1 Redis 索引結構（`ssoproxy`）

保留既有單筆 Token 鍵值 `<token> -> <userJson>`（含 TTL），新增兩組輕量級索引（皆遵循 `CODING_GUIDELINE.md` Key 命名規範）：

1. **全域線上 `idno` 排序集合（Sorted Set）**
   * **Key：** `ssoproxy:tokens:active_idnos`
   * **Member：** `{idno}`（例如 `Y789000130`、`admin`）
   * **Score：** 該 `idno` 目前最晚到期的 Unix Timestamp（秒）
   * **用途：**
     * 查詢前以 `ZREMRANGEBYSCORE ssoproxy:tokens:active_idnos -inf <nowUnix>` 一次性清除已全部自然過期的 `idno`。
     * 依 Score 由大到小（剩餘有效期最長／最近活躍在前）排序並支援分頁查詢。
2. **單一 `idno` 對應 Token 集合（Set）**
   * **Key：** `ssoproxy:tokens:idno:{idno}`
   * **Members：** 該 `idno` 目前簽發的 JWE Token 字串集合
   * **TTL：** 寫入新 Token 時，將此 Set Key 的過期時間延長至不小於新 Token 的 TTL，避免冷門帳號殘留孤兒 Key。

### 4.2 `IRedisDatabase` 擴充介面（`ssoproxy/Repository/Redis/`）

在既有 `GetStringAsync` / `SetStringAsync` / `RemoveAsync` 基礎上，擴充以下最小必要方法：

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

### 4.3 `TokenService` 同步維護機制（`ssoproxy/Services/Auth/`）

* **自動萃取 `idno` (`sub`)**：重用 `TokenService` 既有的 JWE 解密能力，新增內部方法 `TryReadTokenMetadata(string token, out TokenMetadata metadata)`（讀取 `sub`、`iat`、`exp`）。
* **`AddTokenAsync(token, userJson, expiry)`**：
  1. 寫入 `<token> -> <userJson>`（TTL = `expiry ?? TimeSpan.FromMinutes(_tokenExpiryMinutes)`）。
  2. 從 JWE 萃取 `sub`（`idno`）；若存在，加入 `ssoproxy:tokens:idno:{idno}` 並更新 `ssoproxy:tokens:active_idnos` 的 Score（取最大值，避免短 Token 覆蓋長 Token 到期時間）。
* **`RemoveTokenAsync(token)`**：
  1. 刪除 `<token>`。
  2. 從 JWE 萃取 `sub`（`idno`），自 `ssoproxy:tokens:idno:{idno}` 移除該 Token；若該 Set 已無剩餘有效成員，一併刪除 Set Key 並自 `ssoproxy:tokens:active_idnos` 移除 `{idno}`。
* **新增管理方法（`ITokenService`）**：
  * `Task<OnlineTokenPageResult> GetOnlineIdnosAsync(string? idnoKeyword, int page = 1, int pageSize = 100)`
    * 先以 `ZREMRANGEBYSCORE` 清理過期 `idno`。
    * 若有 `idnoKeyword`，於清單中做不區分大小寫的包含篩選（`Contains(..., OrdinalIgnoreCase)`）。
    * 對篩選結果檢核有效 Token（惰性清理該 `idno` Set 內已自然過期的單筆 Token 成員，若某 `idno` 已無任何有效 Token 則順手自索引移除），計算每筆 `idno` 的 `ActiveTokenCount`、`LatestIssuedAtUtc`、`LatestExpiresAtUtc`、`MaxRemainingSeconds` 與 `Tokens` 明細。
    * 依 `page`、`pageSize`（預設 `100`，上限 `200`）回傳分頁結果（`TotalCount`、`TotalPages`、`Page`、`PageSize`、`Items`）。
  * `Task<RevokeIdnoTokensResult> RevokeTokensByIdnoAsync(string idno)`
    * 讀取 `ssoproxy:tokens:idno:{idno}` 所有 Token，逐一刪除 `<token>`，並刪除 `ssoproxy:tokens:idno:{idno}` 與移除 `ssoproxy:tokens:active_idnos` 中的 `{idno}`。
    * 回傳實際刪除的 Token 數量與執行時間。
  * `Task<bool> RevokeSingleTokenAsync(string token)`
    * 複用 `RemoveTokenAsync(token)` 撤銷單筆 Token 並同步維護索引。

---

## 5. API 契約設計

### 5.1 `ssoproxy` 管理端點（`MgrController`, Route: `/api/Mgr`）

所有端點皆受 `GlobalDefenseMiddleware` 保護（`ssoproxymgr` 透過登入後取得的 `SsoproxyAccessToken` Bearer Token 呼叫）：

| HTTP Method & Path | 說明 | 回傳內容 |
| :--- | :--- | :--- |
| `GET /api/Mgr/tokens?idno={keyword}&page=1&pageSize=100` | 查詢線上 `idno` 分頁清單（預設 `page=1, pageSize=100`；可選 `idno` 篩選） | `ResponseEntity`（`Body` 為 `OnlineTokenPageResult`） |
| `POST /api/Mgr/tokens/revoke-idno` | 強制過期指定 `idno` 的所有有效 Token（Body: `{ "idno": "Y789000130" }`） | `ResponseEntity`（`Body` 為 `RevokeIdnoTokensResult`） |
| `POST /api/Mgr/tokens/revoke-token` | 強制過期單筆指定 Token（Body: `{ "token": "eyJ..." }`） | `ResponseEntity`（`Body` 為 `{ revoked: true/false, revokedAt }`） |

> 說明：`revoke-idno` 與 `revoke-token` 均採用 `POST` JSON Body 而非 URL Path 帶參數，避免特殊字元或長 JWE Token 觸發路徑長度限制與 `SecurityFilterMiddleware` 誤判。

### 5.2 `ssoproxymgr` 頁面與 BFF API

* **MVC 頁面路由**：`TokenController` -> `GET /Token`（渲染 `Views/Token/Index.cshtml`），並於 `Views/Shared/_Layout.cshtml` 側邊欄新增「**Token 管理**」選單項目（位於「站停業種設定」下方）。
* **BFF API (`TokenApiController`, Route: `/api/tokens`, `[Authorize]`)**：
  * `GET /api/tokens?idno={keyword}&page=1&pageSize=100`
  * `POST /api/tokens/revoke-idno`
  * `POST /api/tokens/revoke-token`
* **Service (`TokenManagerService`)**：透過 `IHttpClientFactory` 與 `IHttpContextAccessor` 帶入 `SsoproxyAccessToken` Bearer Token 呼叫 `ssoproxy` 的 `/api/Mgr/tokens*` 端點，並遵循 `gd.Util.Profiler` 與 `gd.Core.GDException` / `gd.Util.Util` 規範。

---

## 6. 畫面配置草圖 (`ssoproxymgr/Views/Token/Index.cshtml`)

沿用既有 Purple Admin 風格（與「站停業種設定」及「公告欄管理」一致）：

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

* **點擊「強制過期」**：彈出確認 Modal（顯示目標 `idno`、目前有效 Token 數量；若為當前登入帳號額外顯示紅色警告），確認後呼叫 `POST /api/tokens/revoke-idno`，成功後顯示撤銷筆數並自動重新整理當前頁。
* **點擊「檢視」**：開啟明細 Modal，列出該 `idno` 底下所有有效 Token（顯示遮罩摘要如 `eyJhbGci...aBc123`、簽發時間、到期時間、剩餘秒數），並可於明細內點擊「單筆強制過期」或「全部強制過期」。

---

## 7. 規範遵循與測試規劃

* **程式碼規範**：嚴格遵循 [CODING_GUIDELINE.md](../../../CODING_GUIDELINE.md)（4 格空白縮排、`gd.Util.Profiler` 三點式日誌、`gd.Util.Util.IsEmpty`、`gd.Core.GDException`、`.editorconfig` 命名規則）。
* **單元測試（`ssoproxy.Tests/TokenServiceTests.cs`）**：
  1. `AddTokenAsync` 同步建立 `active_idnos` 與 `idno` Set 索引。
  2. `GetOnlineIdnosAsync` 預設分頁（100 筆）與 `idno` 關鍵字篩選正確，且會自動清理已過期項目。
  3. `RevokeTokensByIdnoAsync` 刪除該 `idno` 全部多筆 Token 並清空索引，驗證後呼叫 `ValidateTokenAsync` 立即失效。
  4. `RemoveTokenAsync` 單筆撤銷後，若該 `idno` 仍有其他 Token 則保留索引，若為最後一筆則移除 `active_idnos`。
* **建置與格式驗證**：針對 `ssoproxy`、`ssoproxymgr` 與 `ssoproxy.Tests` 執行 `dotnet build`、`dotnet format --verify-no-changes` 與 `dotnet test`。

---

## 8. 設計預設決定說明（供您確認或微調）
1. **分頁每頁筆數**：預設固定 `100` 筆，後端上限 `200` 筆。
2. **`idno` 查詢方式**：採不區分大小寫的子字串篩選（輸入完整 `idno` 或前綴皆可查到）。
3. **明細操作**：除了一鍵將整個 `idno` 強制過期外，一併提供「檢視」Modal 查看多裝置 Token 明細與單筆撤銷，方便排查異常。
4. **上線前舊 Token**：不額外增加每次請求的 `revoked_at` Redis 查詢，以維持高吞吐量；舊 Token 於 30 分鐘 TTL 後自然淘汰。
