# 專案文件總索引 (Documentation Index)

本目錄採「**依文件角色拆分**」方式管理專案生命週期文件，讓開發人員與 Antigravity AI 代理人都能精準按需讀取，並透過編號建立「需求 → SA → SD → 測試案例 → 程式碼」的完整追溯性（Traceability）。

---

## 目錄結構與命名規則

| 目錄 | 文件角色 | 命名規則 | 樣板 |
| :--- | :--- | :--- | :--- |
| `docs/requirements/` | **功能需求文件 (PRD / Requirements)** | `<feature-slug>.md` | [_template.md](./requirements/_template.md) |
| `docs/sa/` | **系統分析文件 (SA)** | `<feature-slug>-sa.md` | [_template.md](./sa/_template.md) |
| `docs/sd/` | **系統設計文件 (SD)** | `<feature-slug>-sd.md` | [_template.md](./sd/_template.md) |
| `docs/testing/` | **測試計畫與測試案例 (Test Cases)** | `<feature-slug>-test-cases.md` | [_template.md](./testing/_template.md) |
| `docs/adr/` | **架構決策紀錄 (ADR)** | `NNNN-<decision-slug>.md` | [_template.md](./adr/_template.md) |
| `docs/deployment/` | **部署與維運規劃 (Deployment)** | `<env>-deployment-plan.md` | — |

> **命名建議**：`<feature-slug>` 統一使用小寫 kebab-case（例如 `token-management`、`account-transfer`），讓四份文件能以相同前綴對應：
> - `docs/requirements/token-management.md`
> - `docs/sa/token-management-sa.md`
> - `docs/sd/token-management-sd.md`
> - `docs/testing/token-management-test-cases.md`

---

## 與根目錄文件的分工

* [GEMINI.md](../GEMINI.md)：Antigravity 自動載入的核心規則、專案拓撲與文件索引（保持精簡，不放完整規格）。
* [DESIGN.md](../DESIGN.md)：全系統架構藍圖、分層邊界、共用的錯誤處理與可觀測性規範（SSOT）。
* [CODING_GUIDELINE.md](../CODING_GUIDELINE.md)：程式碼風格、命名規則、Redis Key 規範與安全檢查標準。

---

## 追溯編號規則 (Traceability IDs)

為方便文件間交叉驗證與 AI 檢核遺漏，建議使用以下編號前綴：

* **功能需求**：`REQ-01`, `REQ-02`（驗收條件：`AC-01`, `AC-02`）
* **系統分析**：`UC-01`（Use Case）、`BR-01`（商業規則）、`NFR-01`（非功能需求）
* **系統設計**：`API-01`、`DATA-01`、`SEQ-01`、`ERR-01`
* **測試案例**：`TC-01`, `TC-02`（每個測試案例須標註對應的 `REQ-xx` / `AC-xx` / `BR-xx`）

---

## 功能文件總表 (Feature Documents)

| Feature Slug | 功能名稱 | 需求 (PRD) | 系統分析 (SA) | 系統設計 (SD) | 測試案例 (Test Cases) | 狀態 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `ssoproxy-core` | SSO Proxy 核心邊緣防禦與代理 | — | [sa](./sa/ssoproxy-core-sa.md) | [sd](./sd/ssoproxy-core-sd.md) | — | 已實作（串接範例見 [ssoproxy/README.md](../ssoproxy/README.md)） |
| `token-management` | Token 管理 | [requirements](./requirements/token-management.md) | [sa](./sa/token-management-sa.md) | [sd](./sd/token-management-sd.md) | [test-cases](./testing/token-management-test-cases.md) | 已實作 |
| `captcha-service` | 獨立圖形驗證碼服務 | [requirements](./requirements/captcha-service.md) | [sa](./sa/captcha-service-sa.md) | [sd](./sd/captcha-service-sd.md) | [test-cases](./testing/captcha-service-test-cases.md) | 已實作 |
| `refresh-token` | Refresh Token 與過期通知 | [requirements](./requirements/refresh-token.md) | [sa](./sa/refresh-token-sa.md) | [sd](./sd/refresh-token-sd.md) | [test-cases](./testing/refresh-token-test-cases.md) | 已實作 |
| `e2e-playwright` | 全系統 Playwright E2E 測試 | — | — | — | [test-cases](./testing/e2e-playwright-test-cases.md) | 已實作 |
| `stress-test` | 全系統壓力測試計劃與 k6 套件 | — | — | — | [stress-test-plan](./testing/stress-test-plan.md) | 已規劃 |

---

## 架構決策紀錄 (ADR)

| 編號 | 決策標題 | 日期 | 狀態 |
| :--- | :--- | :--- | :--- |
| [ADR-0001](./adr/0001-defer-kubernetes-adoption.md) | 短期內不導入 Kubernetes（採 Linux VM + Docker Compose 分階段演進） | `2026-12-31` | 已採納 |

---

## 部署與維運文件 (Deployment)

| 文件 | 說明 | 狀態 | 關聯決策 |
| :--- | :--- | :--- | :--- |
| [production-deployment-plan.md](./deployment/production-deployment-plan.md) | SSO Proxy 正式環境部署規劃書與方案比較報告 | Draft | [ADR-0001](./adr/0001-defer-kubernetes-adoption.md) |

---

## 既有歷史文件

* [2026-11-29-token-management-design.md](./superpowers/specs/2026-11-29-token-management-design.md)：原始合併式設計規格（已拆分至上方 `token-management` 四份正式文件，原檔保留供歷史追溯）。
