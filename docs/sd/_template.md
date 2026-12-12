# [功能名稱] 系統設計文件 (System Design, SD)

> **Feature Slug：** `<feature-slug>`  
> **版本 / 日期：** `v1.0` / `YYYY-MM-DD`  
> **狀態：** `草稿 (Draft)` / `審核中 (Review)` / `已定案 (Approved)`  
> **對應文件：**
> - 需求：[../requirements/<feature-slug>.md](../requirements/<feature-slug>.md)
> - SA：[../sa/<feature-slug>-sa.md](../sa/<feature-slug>-sa.md)
> - 測試案例：[../testing/<feature-slug>-test-cases.md](../testing/<feature-slug>-test-cases.md)
> - 專案架構規範：[../../DESIGN.md](../../DESIGN.md) / [../../CODING_GUIDELINE.md](../../CODING_GUIDELINE.md)

---

## 1. 設計方案選擇與取捨 (Design Decision)

若有多個方案比較，簡述選用方案與理由；重大架構決策另建 `docs/adr/NNNN-<slug>.md`。

| 方案 | 做法摘要 | 優缺點與取捨 | 結論 |
| :--- | :--- | :--- | :--- |
| 方案 A | | | 選用 |
| 方案 B | | | 捨棄 |

---

## 2. 模組架構與受影響檔案 (Component & File Layout)

遵循 `Controller -> Service -> Repository / Proxy` 與自動 DI 慣例（`I{ClassName}`）：

| 專案 / 模組 | 檔案路徑 | 異動類型 | 職責說明 |
| :--- | :--- | :--- | :--- |
| `ssoproxy` | `Services/...` | 新增 / 修改 | |
| `ssoproxy` | `Controllers/...` | 新增 / 修改 | |
| `target-web3` | `app/pages/...` | 新增 / 修改 | |

---

## 3. 資料模型與儲存設計 (Data & Cache Design)

### 3.1 資料庫 Schema（SQL Server）
* 資料表 / 欄位 / 索引變更（如無請填「無」）。

### 3.2 Redis Key 設計
| 編號 | Key Pattern | Data Type | TTL | Value 格式與清理策略 |
| :--- | :--- | :--- | :--- | :--- |
| `DATA-01` | `ssoproxy:<domain>:<key>` | String / Set / ZSet | | |

---

## 4. API 契約設計 (API Contracts)

### `API-01`：`[METHOD] /api/...`（對應 `UC-01`）
* **認證與中介軟體：** 例如 `GlobalDefenseMiddleware`（`Authorization: Bearer <JWE>`）
* **Request Header / Query / Body：**
  ```json
  {}
  ```
* **Response Body（`ResponseEntity`）：**
  ```json
  {
    "code": "00-000",
    "message": "Success",
    "body": {}
  }
  ```

---

## 5. 關鍵時序圖 (Sequence Diagram)

```mermaid
sequenceDiagram
    participant Client
    participant Controller
    participant Service
    participant Repo as Redis/DB

    Client->>Controller: HTTP Request
    Controller->>Service: ExecuteAsync()
    Service->>Repo: Read / Write
    Repo-->>Service: Result
    Service-->>Controller: DTO
    Controller-->>Client: ResponseEntity
```

---

## 6. 例外處理、錯誤碼與日誌規範 (Errors & Observability)

* **例外拋出**：一律使用 `GDException` + `GDExCode`（禁止裸拋一般例外）。

| 編號 | Error Code (`GDExCode`) | HTTP Status | 觸發條件 | 日誌前綴 / 等級 |
| :--- | :--- | :--- | :--- | :--- |
| `ERR-01` | | | | `Warn` / `Error` |

* **Profiler / Log 追蹤**：標明須使用 `gd.Util.Profiler.StartLog` 與既有 `[SSO_*]` 日誌前綴的位置，並確認不記錄密碼、Token 明文或 Secret。

---

## 7. 設定變更與部署注意事項 (Configuration & Rollout)

* `appsettings.json` / `.env` / `docker-compose.yml` 異動項目
* 相容性與回滾（Rollback）策略
