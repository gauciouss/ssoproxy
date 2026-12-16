# Playwright E2E 自動化測試計畫與測試案例文件 (Test Plan & Test Cases)

> **Feature Slug：** `e2e-playwright`  
> **版本 / 日期：** `v1.0` / `2026-12-16`  
> **狀態：** `已通過實機驗收 (Verified - 2026-12-16)`  
> **對應架構文件：**
> - 系統總覽：[../../DESIGN.md](../../DESIGN.md)
> - 驗證碼整合：[./captcha-service-test-cases.md](./captcha-service-test-cases.md)
> - Refresh Token 機制：[./refresh-token-test-cases.md](./refresh-token-test-cases.md)
> - Token 管理後台：[./token-management-test-cases.md](./token-management-test-cases.md)

---

## 1. 測試範圍與架構策略 (Test Scope & Strategy)

* **執行定位**：純本機開發 / QA 手動觸發驗收（不串接 CI）。
* **測試環境拓撲**：
  * 沿用根目錄 [docker-compose.yml](../../docker-compose.yml)（沿用 `.env` 與本機 MSSQL），搭配 [docker-compose.e2e.yml](../../docker-compose.e2e.yml) 與 [f5-config/f5-ltm.e2e.conf](../../f5-config/f5-ltm.e2e.conf) 覆寫。
  * **Hosts 對應**（須於本機 `/etc/hosts` 設定指向 `127.0.0.1`）：
    * `test1.gd.com` → `target-web1` (`http://test1.gd.com`)
    * `test2.gd.com` → `target-web2` (`http://test2.gd.com`)
    * `test3.gd.com` → `target-web3` (`etreasury`，`http://test3.gd.com`)
  * `ssoproxymgr`：`http://localhost:5001`
* **CAPTCHA 雙層認證策略**：
  * **非登入流程測試**：透過 `POST /api/auth/token` 直接簽發真實 JWE Access/Refresh Token Pair，寫入 `BrowserContext` Cookie，不消耗驗證碼配額。
  * **SsoLogin 完整登入測試**：`sso-poc-captcha` 於 `ASPNETCORE_ENVIRONMENT=Testing` 下啟用 `CaptchaService:Testing:FixedCode`（`ChallengeContentGenerator` 雙重環境鎖定，Production / Development 絕對忽略），同時保留完整 Redis 雜湊儲存、PNG 繪圖與一次性驗證消耗邏輯。
* **併發與資料隔離策略（雙軌 Projects）**：
  * `parallel-chromium`：`e2e/specs/parallel/` 平行執行；每個案例僅透過 `logoutWithBearer` 撤銷該案例自行簽發的 Token，不依 `idno` 全撤銷。
  * `serial-revoke` / `serial-crud`：`e2e/specs/serial/` 依序串行執行並設為相依於平行測試之後，避免共用帳號 `Y789000130` 互踢及共用資料污染；所有 CRUD 案例使用 `[E2E]` 前綴並於 `afterEach` 自動清理。
  * `webview-mobile`（選跑）：使用 `Pixel 5` 視窗驗證 `SsoLogin` 與 `etreasury`。
  * `slow-expiry`（選跑，`@slow`）：搭配 `E2E_TOKEN_EXPIRY_MINUTES=1` 驗證真實 Redis TTL 自然過期觸發 3B 無感續期。

---

## 2. 環境準備與執行指令 (Setup & Commands)

```bash
# 1. 確認 /etc/hosts 已映射 test1.gd.com、test2.gd.com、test3.gd.com -> 127.0.0.1
# 2. 建立本機 E2E 環境變數檔（填入 E2E_MGR_PASSWORD）
cp .env.e2e.example .env.e2e

# 3. 啟動 E2E Override Docker 堆疊
npm run e2e:up

# 4. 執行預設完整 E2E 回歸（parallel-chromium -> serial-revoke -> serial-crud）
npm run e2e

# 其他常用指令
npm run e2e:ui        # 開啟 Playwright UI Mode
npm run e2e:headed    # 有頭瀏覽器執行
npm run e2e:webview   # 模擬 Mobile WebView 視窗執行
npm run e2e:report    # 檢視 HTML 測試報告

# 選跑 @slow 自然過期案例（需先將 TOKEN TTL 設為 1 分鐘重啟容器）
E2E_TOKEN_EXPIRY_MINUTES=1 npm run e2e:up
E2E_TOKEN_EXPIRY_MINUTES=1 npm run e2e:slow
```

---

## 3. E2E 測試案例總表 (Traceability Matrix)

| 案例編號 | 模組 | 對應規則 / 來源 | 測試情境說明 | 對應測試檔案 |
| :--- | :--- | :--- | :--- | :--- |
| `E2E-TC-01` | 登入與驗證碼 | `captcha-service` / `REQ-01` | 未登入造訪受保護頁重導至 `/Home/SsoLogin?returnUrl=...` 且成功載入驗證碼圖片與 `captchaId` | `e2e/specs/parallel/01-sso-login-captcha.spec.ts` |
| `E2E-TC-02` | 登入與驗證碼 | `captcha-service` | 點擊驗證碼圖片刷新，取得全新 `captchaId` | `e2e/specs/parallel/01-sso-login-captcha.spec.ts` |
| `E2E-TC-03` | 登入與驗證碼 | `captcha-service` | 輸入錯誤驗證碼送出，顯示錯誤提示且不簽發 Auth Cookie | `e2e/specs/parallel/01-sso-login-captcha.spec.ts` |
| `E2E-TC-04` | 登入與驗證碼 | `captcha-service` / `refresh-token` | 正確帳密 + Testing 固定碼登入成功，簽發 `HttpOnly` 雙 Cookie 並導回 `returnUrl` | `e2e/specs/parallel/01-sso-login-captcha.spec.ts` |
| `E2E-TC-05` | 登入與驗證碼 | `captcha-service` (防重放) | 重複提交已消耗之 `captchaId`，遭一次性防重放驗證拒絕 | `e2e/specs/parallel/01-sso-login-captcha.spec.ts` |
| `E2E-TC-06` | 登入與驗證碼 | 認證失敗處理 | 正確驗證碼搭配錯誤密碼送出，顯示錯誤訊息且無 Cookie 產生 | `e2e/specs/parallel/01-sso-login-captcha.spec.ts` |
| `E2E-TC-07` | 登入與驗證碼 | Open Redirect 防護 | 惡意外部 `returnUrl` 經 `NormalizeReturnUrl` 正規化為 `/` | `e2e/specs/parallel/01-sso-login-captcha.spec.ts` |
| `E2E-TC-08` | 代理與目標站 | 核心 YARP 轉發 | 已登入造訪 `target-web1` 與 `target-web2`，透過 `/api/Auth/Me` 讀取並渲染 `Y789000130` | `e2e/specs/parallel/02-proxy-target-webs.spec.ts` |
| `E2E-TC-09` | 代理與目標站 | `PathValidatorService` | 未登入存取靜態資源與 `SsoWhitelist` 路徑不被重導至登入頁 | `e2e/specs/parallel/02-proxy-target-webs.spec.ts` |
| `E2E-TC-10` | 代理與目標站 | `refresh-token` 登出 | 於 `target-web1` 點擊登出，清除雙 Cookie 並撤銷原 Token（再次呼叫 `/api/auth/Me` 回 `401`） | `e2e/specs/parallel/02-proxy-target-webs.spec.ts` |
| `E2E-TC-11` | eTreasury | `target-web3` 整合 | 未登入造訪 `test3.gd.com` 導向登入；登入後進入 `/etreasury/index` 並通過 `/etreasury/api/session/check` | `e2e/specs/parallel/03-etreasury-flow.spec.ts` |
| `E2E-TC-12` | eTreasury | `target-web3` 操作流程 | 切換 `出金申請`、`帳務明細`、`出入金帳號查詢/約定` 與 `證券預收款申請` 彈窗，維持登入態 | `e2e/specs/parallel/03-etreasury-flow.spec.ts` |
| `E2E-TC-13` | Refresh Token | `BR-03` 3B 無感續期 | 移除 `sso_token` 保留 `sso_refresh_token`，重新導覽受保護頁自動輪換並補發雙 Cookie | `e2e/specs/parallel/04-refresh-token.spec.ts` |
| `E2E-TC-14` | Refresh Token | `BR-03` AJAX 過期語意 | 移除 `sso_token` 保留 `sso_refresh_token`，AJAX 呼叫 `/api/auth/Me` 回傳 `401` + `SSO-003` | `e2e/specs/parallel/04-refresh-token.spec.ts` |
| `E2E-TC-15` | Refresh Token | 竄改防護 | 竄改 `sso_token` 為無效值（即使保留 Refresh Cookie），不觸發 3B 續期並導回登入 / `SSO-001` | `e2e/specs/parallel/04-refresh-token.spec.ts` |
| `E2E-TC-16` | Refresh Token | `BR-04` / `BR-10` | 驗證 Bearer 輪換、Cookie 模式同源成功且不回傳明文 Refresh Token、跨站 `403` CSRF 及逾寬限期重放撤銷整個 Family | `e2e/specs/parallel/04-refresh-token.spec.ts` |
| `E2E-TC-17` | 安全邊界 | Nginx 邊界防護 | 外部存取 `/captcha/internal/verify` 與 `/captcha/health` 遭 Nginx 回傳 `403` 阻斷 | `e2e/specs/parallel/05-security-boundaries.spec.ts` |
| `E2E-TC-18` | 安全邊界 | `SecurityHeadersMiddleware` | 驗證 `X-Frame-Options`、`Content-Security-Policy (frame-ancestors 'none')`、`Referrer-Policy`、`Cache-Control: no-store` 與 `HttpOnly` Cookie | `e2e/specs/parallel/05-security-boundaries.spec.ts` |
| `E2E-TC-19` | 管理後台 | `ssoproxymgr` 認證與導覽 | 未登入導向 `/Account/Login`、錯誤帳密拒絕、管理員登入後可正常開啟五大管理頁 | `e2e/specs/parallel/06-mgr-readonly.spec.ts` |
| `E2E-TC-20` | 跨系統連動 | `token-management` | 管理員於 `/Token` 明細撤銷單筆 `tokenId`，對應瀏覽器 Session 重新整理立即失效導回登入頁 | `e2e/specs/serial/07-cross-system-revoke.spec.ts` |
| `E2E-TC-21` | 跨系統連動 | `token-management` | 管理員依 `idno` 強制撤銷全部 Token，兩組獨立 Browser Context Session 同步失效 | `e2e/specs/serial/07-cross-system-revoke.spec.ts` |
| `E2E-TC-22` | 管理後台 CRUD | 佈告欄管理 | 以 `[E2E]` 前綴新增、搜尋、編輯、刪除公告並於 `afterEach` 自動清理 | `e2e/specs/serial/08-mgr-stateful-crud.spec.ts` |
| `E2E-TC-23` | 自然過期 (`@slow`) | 真實 Redis TTL 過期 | 於 `E2E_TOKEN_EXPIRY_MINUTES=1` 環境實際等待 65 秒後重載頁面，驗證真實過期觸發 3B 無感續期 | `e2e/specs/slow/09-natural-token-expiry.spec.ts` |

---

## 4. 相關單元測試 (可測性防護與安全回歸)

* `captchaservice.Tests/ChallengeContentGeneratorTests.cs`
  * `TestingEnvironment_WithFixedCode_ReturnsDeterministicFixedCode`：驗證 `Testing` 環境回傳固定驗證碼。
  * `NonTestingEnvironment_IgnoresFixedCode`：驗證 `Production` 與 `Development` 環境強制忽略固定驗證碼設定。
* `ssoproxy.Tests/A05SecurityMisconfigurationTests.cs`
  * `PathValidatorService_SupportsIndexedAndJsonStringWhitelistConfiguration`：驗證 `SsoWhitelist` 支援索引鍵（`SsoWhitelist:0` / `SsoWhitelist__0`）與 JSON 陣列字串兩種組態格式。
  * `Program_SuppressesAntiforgeryDefaultXFrameOptionsHeader`：驗證 `AddAntiforgery` 已啟用 `SuppressXFrameOptionsHeader = true`，避免覆寫 `SecurityHeadersMiddleware` 之 `X-Frame-Options: DENY`。

---

## 5. 實機驗收紀錄 (Verification Log)

* **驗收日期**：`2026-12-16`
* **驗收環境**：Windows 本機 Docker Compose E2E Stack（`docker-compose.yml` + `docker-compose.e2e.yml`，MSSQL `192.168.198.131`，Chromium / Pixel 5）
* **Windows PowerShell 5.1 備註**：需使用 `npm.cmd` 執行指令；執行 `@slow` 測試時以 `$env:E2E_TOKEN_EXPIRY_MINUTES='1'` 設定環境變數。

| 測試套件 / 指令 | 涵蓋範圍 | 結果 | 耗時 |
| :--- | :--- | :--- | :--- |
| `npm.cmd run e2e` (`parallel-chromium` → `serial-revoke` → `serial-crud`) | `E2E-TC-01` ~ `E2E-TC-22` | **22 passed / 0 failed** | `28.0s` |
| `npm.cmd run e2e:webview` (`webview-mobile` / Pixel 5) | `E2E-TC-01` ~ `07`、`11`、`12` | **9 passed / 0 failed** | `6.3s` |
| `$env:E2E_TOKEN_EXPIRY_MINUTES='1'; npm.cmd run e2e:slow` (`slow-expiry`) | `E2E-TC-23`（65s 真實 Redis TTL 過期觸發 3B 無感續期） | **1 passed / 0 failed** | `1.1m` |
| `dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj` | `ssoproxy` 單元測試（含新增白名單與 Antiforgery 標頭測試） | **140 passed / 0 failed** | `1s` |
| `dotnet test captchaservice.Tests/captchaservice.Tests.csproj` | `captchaservice` 單元測試（含 Testing 固定驗證碼測試） | **41 passed / 0 failed** | — |

### 實機驗收期間發現並修復項目
1. **`target-web3/Dockerfile` Windows CRLF 相容**：加入 `sed -i 's/\r$//' /usr/local/bin/docker-entrypoint.sh`，解決 Windows 簽出環境下 `etreasury` 容器啟動失敗問題。
2. **`E2E-TC-09` 白名單環境變數綁定**：修正 `docker-compose.yml` 為 `SsoWhitelist__0: "^/target-web/health$"`，並強化 `PathValidatorService` 相容索引鍵與 JSON 陣列字串。
3. **`E2E-TC-18` 安全標頭一致性**：於 `ssoproxy/Program.cs` 設定 `AntiforgeryOptions.SuppressXFrameOptionsHeader = true` 使 `/Home/SsoLogin` 穩定輸出 `X-Frame-Options: DENY`，並調整 `Server` 標頭斷言相容 Nginx `server_tokens off;` 行為（允許無版本號 `nginx`、禁止版本號與 `Kestrel`）。
4. **E2E 穩定性修正**：修正 `etreasury.page.ts` 嚴格文字定位器、以 `waitForResponse` 消除 `mgr-bulletin.page.ts` / `mgr-token.page.ts` 瞬逝 toast 競態條件，並於 `TC-13` / `TC-20` / `TC-21` / `TC-23` 二次導覽補上 cache-buster query 避開靜態 HTML 啟發式快取。
