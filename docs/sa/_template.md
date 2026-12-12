# [功能名稱] 系統分析文件 (System Analysis, SA)

> **Feature Slug：** `<feature-slug>`  
> **版本 / 日期：** `v1.0` / `YYYY-MM-DD`  
> **狀態：** `草稿 (Draft)` / `審核中 (Review)` / `已定案 (Approved)`  
> **對應需求：** [../requirements/<feature-slug>.md](../requirements/<feature-slug>.md)  
> **關聯文件：**
> - SD：[../sd/<feature-slug>-sd.md](../sd/<feature-slug>-sd.md)
> - 測試案例：[../testing/<feature-slug>-test-cases.md](../testing/<feature-slug>-test-cases.md)

---

## 1. 系統邊界與上下文 (System Context & Scope)

說明本功能涉及哪些子系統（如 `F5`、`ssoproxy`、`ssoproxymgr`、`target-web3`、`Redis Sentinel`、`SQL Server`）以及彼此的職責切分。

```mermaid
flowchart LR
    User["使用者 / App WebView"] --> Proxy["ssoproxy"]
    Proxy --> Target["目標系統 / Backend"]
```

---

## 2. 使用案例分析 (Use Cases)

### `UC-01`：[使用案例名稱]（對應 `REQ-01`）
* **參與者 (Actor)：**
* **觸發事件 (Trigger)：**
* **前置條件 (Preconditions)：**
* **主要成功流程 (Main Flow)：**
  1. 
  2. 
* **替代與例外流程 (Alternative / Exception Flows)：**
  * **E1：**
* **後置條件 (Postconditions)：**

---

## 3. 業務流程與狀態轉換 (Business Flow & State Machine)

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Active
    Active --> Revoked
    Revoked --> [*]
```

---

## 4. 商業規則與資料檢核 (Business Rules)

| 規則編號 | 對應需求 | 規則內容 | 違反時的處理方式 |
| :--- | :--- | :--- | :--- |
| `BR-01` | `REQ-01` | | |
| `BR-02` | `REQ-02` | | |

---

## 5. 權限與資安分析 (Security & Authorization Matrix)

| 操作項目 | 角色 / 認證方式 | 授權檢核點 | PII / 敏感資料遮罩與稽核需求 |
| :--- | :--- | :--- | :--- |
| | | | |

---

## 6. 非功能需求 (Non-Functional Requirements)

| 編號 | 類別 | 具體要求 |
| :--- | :--- | :--- |
| `NFR-01` | 效能 / 併發 | 例如：P95 回應時間 < 200ms、不可使用 Redis `KEYS *` |
| `NFR-02` | 可用性 / 容錯 | 例如：多節點 Active-Active 即時生效、Redis Sentinel 故障切換 |
| `NFR-03` | 可觀測性 / 稽核 | 例如：NLog 結構化日誌前綴、`gd.Util.Profiler` 追蹤 |
| `NFR-04` | 向後相容性 | 例如：既有 API / Token 格式維持相容 |
