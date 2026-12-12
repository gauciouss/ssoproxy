# [功能名稱] 測試計畫與測試案例文件 (Test Plan & Test Cases)

> **Feature Slug：** `<feature-slug>`  
> **版本 / 日期：** `v1.0` / `YYYY-MM-DD`  
> **狀態：** `草稿 (Draft)` / `測試中 (In Progress)` / `已完成 (Verified)`  
> **對應文件：**
> - 需求：[../requirements/<feature-slug>.md](../requirements/<feature-slug>.md)
> - SA：[../sa/<feature-slug>-sa.md](../sa/<feature-slug>-sa.md)
> - SD：[../sd/<feature-slug>-sd.md](../sd/<feature-slug>-sd.md)

---

## 1. 測試範圍與策略 (Test Scope & Strategy)

* **測試層級**：
  * [ ] 單元測試（後端 `ssoproxy.Tests`：xUnit + Moq / 前端 `target-web3/tests`：Vitest）
  * [ ] 整合 / API 測試
  * [ ] 安全與邊界測試（如 Auth Bypass、XSS、Injection、Open Redirect、PII 遮罩）
  * [ ] 手動 / E2E 驗證（Docker Compose 環境）
* **Mock / Stub 策略**：說明哪些外部相依（如 `IRedisDatabase`、`HttpClient`、時間來源）須 Mock。

---

## 2. 單元測試案例清單 (Unit Test Cases)

| 案例編號 | 對應需求 / 規則 | 測試類別與方法 (SUT) | 情境類型 | 前置條件與輸入 (Arrange / Act) | 預期結果 (Assert) | 對應測試檔案 | 狀態 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `TC-01` | `REQ-01` / `AC-01` | `Service.MethodAsync` | 正常路徑 | | | `ssoproxy.Tests/...Tests.cs` | ⬜ |
| `TC-02` | `REQ-01` / `BR-01` | `Service.MethodAsync` | 異常 / 錯誤碼 | | 拋出 `GDException(...)` | `ssoproxy.Tests/...Tests.cs` | ⬜ |
| `TC-03` | `REQ-01` / `NFR-01` | `Service.MethodAsync` | 邊界條件 | | | `ssoproxy.Tests/...Tests.cs` | ⬜ |

> 狀態標記：`⬜ 待實作` / `✅ 通過` / `❌ 失敗` / `⏭️ 略過`

---

## 3. 整合與端對端驗證案例 (Integration / E2E Cases)

| 案例編號 | 對應 AC | 操作步驟 | 預期結果（含 HTTP 狀態、Header、日誌） | 驗證狀態 |
| :--- | :--- | :--- | :--- | :--- |
| `E2E-01` | `AC-01` | | | ⬜ |

---

## 4. 測試執行指令與紀錄 (Execution & Evidence)

```bash
# 後端單元測試
dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj

# 指定單一測試類別
dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj --filter "FullyQualifiedName~<TestClassName>"

# 前端單元測試（target-web3）
cd target-web3 && npm test
```

* **最近執行結果**：
  * 日期：`YYYY-MM-DD`
  * 執行範圍：
  * 結果摘要：`Passed: X, Failed: 0, Skipped: 0`
