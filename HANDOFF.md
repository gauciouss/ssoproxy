# Playwright E2E 自動化測試與環境建置 — 對話交接文件 (HANDOFF)

> **建立日期：** `2026-12-16`  
> **Feature Slug：** `e2e-playwright`  
> **目標模組：** `e2e/`、`captchaservice`、`captchaservice.Tests`、`f5-config`、`docker-compose.e2e.yml`、`docs/testing/`  
> **目前狀態：** Playwright E2E 架構、23 支測試案例（`E2E-TC-01` ~ `E2E-TC-23`）、`captchaservice` Testing 固定驗證碼與單元測試、Docker E2E Override 與規格文件皆已實作並完成靜態／單元驗證；**待於本機啟動 Docker Compose E2E 環境進行實機瀏覽器全套跑測與微調**（前次 `2026-12-15` `refresh-token` 交接項目已完成實作）。

---

## 1. 目前開發進度與已完成項目

### 1.1 已定案架構決策（`/grill-me` 共識）
| 決策項目 | 定案內容 |
| :--- | :--- |
| **測試範圍** | 涵蓋全系統核心流程：`ssoproxy` 登入／代理、`target-web1` / `target-web2` / `target-web3 (etreasury)`、`ssoproxymgr` 管理後台、跨系統 Token 撤銷連動與安全邊界。 |
| **執行場景** | 純本機開發／QA 手動觸發驗收（不串接 GitHub Actions CI，已移除預設產生的 `.github/workflows/playwright.yml`）。 |
| **環境拓撲** | 沿用 [docker-compose.yml](docker-compose.yml)（共用本機 `.env` 與 MSSQL），新增 [docker-compose.e2e.yml](docker-compose.e2e.yml) Override 負責 `Testing` 模式、放寬限流與短 TTL 切換。 |
| **本機 Host 對應** | `/etc/hosts` 映射 `test1.gd.com`、`test2.gd.com`、`test3.gd.com` → `127.0.0.1`：<br>• `target-web1` → `http://test1.gd.com`<br>• `target-web2` → `http://test2.gd.com`<br>• `target-web3` (`etreasury`) → `http://test3.gd.com`<br>• `ssoproxymgr` → `http://localhost:5001` |
| **CAPTCHA 雙層策略** | 非登入業務測試透過 `POST /api/auth/token` 簽發真實雙憑證注入 Cookie；`SsoLogin` 完整登入測試則透過 `captchaservice` 僅限 `ASPNETCORE_ENVIRONMENT=Testing` 啟用之 `CaptchaService:Testing:FixedCode` 驗證真實 Redis 雜湊儲存與一次性消耗。 |
| **Refresh Token 驗證策略** | 不改動 `TokenService.cs`：一般回歸藉由「移除 `sso_token` Cookie、保留 `sso_refresh_token`」立即觸發正式 BR-03（3B 現場無感續期與 AJAX `401 SSO-003`）；真實等待 1 分鐘自然過期拆入 `@slow` 專案選跑。 |
| **併發與隔離策略** | 雙軌 Playwright Projects：`parallel-chromium` 平行執行（Teardown 僅撤銷該案例自行簽發之單筆 Token）；`serial-revoke` → `serial-crud` 依序串行接續於平行測試之後，並於 `afterEach` 自動清理 `[E2E]` 測試資料。 |
| **目錄與瀏覽器矩陣** | 統一收斂至 `e2e/`（移除重複的 `tests/`），預設跑 Desktop Chromium，並保留可選 `webview-mobile`（`Pixel 5`）與 `slow-expiry`（`@slow`）。 |
| **文件與追溯** | 對齊 `doc-driven-dev` 規範，產出 [docs/testing/e2e-playwright-test-cases.md](docs/testing/e2e-playwright-test-cases.md) 並同步更新 [docs/README.md](docs/README.md) 與 [.agents/rules/testing.md](.agents/rules/testing.md)。 |

### 1.2 已通過之建置與靜態驗證
* `dotnet test captchaservice.Tests/captchaservice.Tests.csproj`：**通過 41、失敗 0、略過 0**（含新增的 2 支 `ChallengeContentGeneratorTests`）。
* `npx playwright test --list --project=parallel-chromium --project=serial-revoke --project=serial-crud --project=webview-mobile --project=slow-expiry`：完整列出 9 支規格檔共 **32 筆測試項目**（涵蓋 `E2E-TC-01` ~ `E2E-TC-23`），TypeScript 編譯與設定無錯誤。
* `docker compose -f docker-compose.yml -f docker-compose.e2e.yml config --quiet`：YAML 合併語法驗證通過（Exit Code `0`）。

---

## 2. 已修改、新增與刪除檔案清單

### 2.1 已修改檔案 (Modified)
* [captchaservice/Services/ChallengeContentGenerator.cs](captchaservice/Services/ChallengeContentGenerator.cs)：加入可選 `IHostEnvironment?` / `IConfiguration?` DI 建構子與 `TryGetTestingFixedCode`，雙重鎖定僅於 `Testing` 環境啟用固定驗證碼。
* [captchaservice.Tests/ChallengeContentGeneratorTests.cs](captchaservice.Tests/ChallengeContentGeneratorTests.cs)：新增 `TestingEnvironment_WithFixedCode_ReturnsDeterministicFixedCode` 與 `NonTestingEnvironment_IgnoresFixedCode` 單元測試。
* [captchaservice/appsettings.json](captchaservice/appsettings.json)：`CaptchaService:Apps[0]:AllowedOrigins` 補入 `http://test3.gd.com`。
* [f5-config/f5-ltm.conf](f5-config/f5-ltm.conf)：`server_name` 補入 `test3.gd.com`。
* [package.json](package.json)：新增 `e2e:up`、`e2e:down`、`e2e`、`e2e:parallel`、`e2e:serial`、`e2e:webview`、`e2e:slow`、`e2e:ui`、`e2e:headed`、`e2e:report` 指令。
* [playwright.config.ts](playwright.config.ts)：設定 `testDir: './e2e/specs'`、`globalSetup`、失敗診斷產物及 5 個 Projects。
* [.gitignore](.gitignore)：加入 `.env.e2e` 避免誤提交本機測試密碼。
* [docs/README.md](docs/README.md)：總表補入 `e2e-playwright` 連結。
* [.agents/rules/testing.md](.agents/rules/testing.md)：新增 Playwright E2E 目錄、環境與隔離規範。

### 2.2 已新增檔案 (Added)
* [docker-compose.e2e.yml](docker-compose.e2e.yml)：E2E 測試環境 Override 設定。
* [f5-config/f5-ltm.e2e.conf](f5-config/f5-ltm.e2e.conf)：保留正式 403 阻斷規則並放寬驗證碼限流之 E2E Nginx 組態。
* [.env.e2e.example](.env.e2e.example)：本機 `.env.e2e` 環境變數範本（**注意：使用者的本機 `.env.e2e` 已存在於工作區且已列入 `.gitignore`**）。
* [docs/testing/e2e-playwright-test-cases.md](docs/testing/e2e-playwright-test-cases.md)：`E2E-TC-01` ~ `E2E-TC-23` 完整測試案例追溯文件。
* `e2e/` 核心骨架與 23 支測試案例：
  * `e2e/global-setup.ts`
  * `e2e/utils/`：`env.ts`、`api-client.ts`、`cookie.ts`
  * `e2e/fixtures/`：`auth.fixture.ts`、`mgr.fixture.ts`、`test.ts`
  * `e2e/pages/`：`sso-login.page.ts`、`target-web1.page.ts`、`target-web2.page.ts`、`etreasury.page.ts`、`mgr-login.page.ts`、`mgr-token.page.ts`、`mgr-bulletin.page.ts`
  * `e2e/specs/parallel/`：`01-sso-login-captcha.spec.ts`、`02-proxy-target-webs.spec.ts`、`03-etreasury-flow.spec.ts`、`04-refresh-token.spec.ts`、`05-security-boundaries.spec.ts`、`06-mgr-readonly.spec.ts`
  * `e2e/specs/serial/`：`07-cross-system-revoke.spec.ts`、`08-mgr-stateful-crud.spec.ts`
  * `e2e/specs/slow/`：`09-natural-token-expiry.spec.ts`

### 2.3 已刪除檔案 (Removed)
* `tests/example.spec.ts`（及 `tests/` 空目錄）
* `e2e/example.spec.ts`
* `.github/workflows/playwright.yml`（及 `.github/` 空目錄）

---

## 3. 踩坑紀錄與設計注意點 (Lessons Learned & Pitfalls)

1. **CAPTCHA Redis 僅存 SHA-256 雜湊且 Nginx 嚴格限流 (`10r/m`)**：
   * `ChallengeService` 不儲存明文驗證碼，且 [f5-config/f5-ltm.conf](f5-config/f5-ltm.conf) 對 `/captcha/api/v1/challenges` 設有 `10r/m (burst=10)` 限流，多測試同時開啟登入頁立即觸發 `429`。
   * 解法：透過 [docker-compose.e2e.yml](docker-compose.e2e.yml) 掛載 [f5-config/f5-ltm.e2e.conf](f5-config/f5-ltm.e2e.conf)（放寬至 `120r/m burst=60`），並於 `Testing` 環境啟用確定性驗證碼；業務測試則直接走 `/api/auth/token`。
2. **Refresh Token 最小 TTL 為整數 1 分鐘 & BR-03 觸發機制**：
   * `Jwe:TokenExpiryMinutes` 為整數分鐘，無法設定為數秒。但檢查 [GlobalDefenseMiddleware.cs](ssoproxy/Middleware/GlobalDefenseMiddleware.cs) 後確認：**移除 `sso_token` Cookie 並保留 `sso_refresh_token`** 即可於 1 秒內直接觸發正式 BR-03（瀏覽器導覽進 3B 無感續期，AJAX `/api/auth/Me` 回傳 `401 SSO-003`）；而竄改無效 `sso_token` 則必須不續期直接導回登入頁。真實等待 65 秒自然過期獨立拆至 `@slow` 案例 `E2E-TC-23`。
3. **共用測試帳號互踢與 Playwright `workers` 設計限制**：
   * `LoginService` 目前僅內建 `Y789000130` 與管理員帳密，且 Playwright 的 `workers` 為頂層全域設定、不能 per-project 個別設 `workers: 1`。
   * 解法：平行專案的 Teardown 嚴禁呼叫依帳號全撤銷，一律改用 `logoutWithBearer` 撤銷單筆 Token；串行專案則透過 `dependencies` 鏈式排程（`parallel-chromium` → `serial-revoke` → `serial-crud`）確保完全錯開。`E2E-TC-20` 更於測試前後查詢 `ssoproxymgr` `/api/tokens?idno=...` 比對差集找出精準 `tokenId`，避免受殘留開發 Token 干擾。
4. **`test3.gd.com` (`etreasury`) CORS Origin 與 Host 遺漏**：
   * 原組態未將 `test3.gd.com` 列入 `captchaservice` `AllowedOrigins` 與 Nginx `server_name`，已補齊。另 `target-web3/nginx.conf` 會將 `/` 轉址至 `/etreasury/index`。
5. **未安裝 `dotenv` 套件**：
   * 根目錄 `package.json` 並無 `dotenv`，因此在 [e2e/utils/env.ts](e2e/utils/env.ts) 直接使用 Node `fs` 實作零依賴解析 `.env.e2e`，並自動 fallback 讀取根目錄 `.env` 的 `MGR_USERNAME` / `MGR_PASSWORD`。
6. **逾寬限期重放偵測須等待 > 10 秒**：
   * `ssoproxy/appSettings.json` 預設 `RefreshGraceWindowSeconds: 10`，因此 `E2E-TC-16` 驗證 Reuse Detection 全 Family 撤銷時，須等待 `11_000ms` 後再重放舊 Refresh Token（已設定 `test.setTimeout(35_000)`）。
7. **本機 CLI PATH 與瀏覽器安裝注意**：
   * 非互動式 shell 中 `dotnet` 位於 `/usr/local/share/dotnet/dotnet`，若出現 `command not found: dotnet` 須將 `/usr/local/share/dotnet` 加入 `PATH`。
   * 本機若尚未下載 Playwright Chromium 二進位檔，初次跑測前須執行 `npx playwright install chromium`。

---

## 4. 下一步待辦 (Next Steps) & 執行指令

1. **檢查 `.env.e2e` 與 `/etc/hosts`**：
   * 確認 `.env.e2e` 內的 `E2E_MGR_PASSWORD` 已填妥（若留空會自動 fallback 讀取 `.env` 的 `MGR_PASSWORD`）。
   * 確認本機 `/etc/hosts` 包含：`127.0.0.1 test1.gd.com test2.gd.com test3.gd.com`。
2. **啟動 E2E 容器堆疊並進行實機全套跑測**：
   ```bash
   # 初次或修改過後端/Nginx 後務必含 --build 重建
   npm run e2e:up

   # 執行預設完整回歸 (parallel-chromium -> serial-revoke -> serial-crud)
   npm run e2e
   ```
3. **實機微調與檢查重點**（若出現紅字可優先排查以下項目）：
   * 確認 YARP（`ssoproxymgr` / MSSQL 內已發布的路由）是否正確將 `test1.gd.com`、`test2.gd.com`、`test3.gd.com` 分別轉發至 `target-web1`、`target-web2`、`etreasury`。
   * 確認 `E2E-TC-09` 的 `/target-web/health` 實際路由回應狀態是否與預期一致。
   * 確認 `E2E-TC-19` 中 `ssoproxymgr` 登入及五大頁面於現有 MSSQL 連線下皆正常載入。
4. **選跑專案驗證與報告檢視**：
   ```bash
   # 檢視失敗截圖 / Trace / 報告
   npm run e2e:report

   # 跑 Mobile WebView 視窗驗證
   npm run e2e:webview

   # 跑 @slow 1 分鐘自然過期案例
   E2E_TOKEN_EXPIRY_MINUTES=1 npm run e2e:up
   E2E_TOKEN_EXPIRY_MINUTES=1 npm run e2e:slow
   ```
5. **結案收尾**：
   * 全數通過後，將實際跑測日期與結果回填至 [docs/testing/e2e-playwright-test-cases.md](docs/testing/e2e-playwright-test-cases.md)。
   * 檢查 `git status` 確認 `.env.e2e` 未被納入版控後再進行 `git commit`。
