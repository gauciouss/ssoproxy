# Playwright E2E 自動化測試操作指南

本目錄存放 SSO Proxy 專案的端對端（End-to-End）自動化測試套件，使用 Playwright 驗證完整的跨服務整合流程，涵蓋：

- **Nginx Edge Load Balancer**（`f5-config/f5-ltm.e2e.conf`）
- **SSO Proxy 雙節點**（`ssoproxy`）
- **驗證碼服務**（`captchaservice`）
- **受保護目標網站**（`target-web1`、`target-web2`、`target-web3 / etreasury`）
- **管理後台**（`ssoproxymgr`）

> 相關設定與追蹤文件：
> - Playwright 設定：[../playwright.config.ts](../playwright.config.ts)
> - NPM 測試腳本：[../package.json](../package.json)
> - Docker E2E 覆寫設定：[../docker-compose.e2e.yml](../docker-compose.e2e.yml)
> - 環境變數範本：[../.env.e2e.example](../.env.e2e.example)
> - 測試案例規格書與驗收紀錄：[../docs/testing/e2e-playwright-test-cases.md](../docs/testing/e2e-playwright-test-cases.md)

---

## 一、事前準備

### 1. 軟體需求與套件安裝

- **Node.js 18+** 與 **Docker Desktop / Docker Compose**
- 於專案根目錄安裝 npm 相依套件與 Playwright Chromium 瀏覽器：

```bash
npm install
npx playwright install chromium
```

> **Windows PowerShell 5.1 注意事項**：若系統的 `ExecutionPolicy` 阻擋 `npm.ps1` / `npx.ps1`，請改用 `npm.cmd` 與 `npx.cmd`（例如 `npm.cmd run e2e`、`npx.cmd playwright show-report`）。

### 2. 本機 Hosts 對應

請於本機 hosts 檔案加入以下對應，指向 `127.0.0.1`：

- Windows：`C:\Windows\System32\drivers\etc\hosts`
- macOS / Linux：`/etc/hosts`

```text
127.0.0.1 test1.gd.com test2.gd.com test3.gd.com
```

### 3. 環境變數檔設定

1. 確認專案根目錄已有 `.env`（供 `docker-compose.yml` 使用，包含 `REDIS_PASSWORD`、`JWE_SECRET`、`MSSQL_PASSWORD`、`MGR_USERNAME`、`MGR_PASSWORD` 等），且目標 SQL Server 可正常連線。
2. 從範本複製建立 `.env.e2e`（此檔已被 `.gitignore` 排除）：

```powershell
# PowerShell
Copy-Item .env.e2e.example .env.e2e
```

```bash
# Bash
cp .env.e2e.example .env.e2e
```

3. 編輯 `.env.e2e`，確認管理後台密碼與測試參數：

| 變數名稱 | 預設值 | 說明 |
| --- | --- | --- |
| `E2E_TARGET1_URL` | `http://test1.gd.com` | `target-web1` 入口 URL（經 Nginx） |
| `E2E_TARGET2_URL` | `http://test2.gd.com` | `target-web2` 入口 URL（經 Nginx） |
| `E2E_TARGET3_URL` | `http://test3.gd.com` | `target-web3 (etreasury)` 入口 URL（經 Nginx） |
| `E2E_MGR_URL` | `http://localhost:5001` | `ssoproxymgr` 管理後台 URL |
| `E2E_SSO_USERNAME` | `Y789000130` | SSO 測試帳號（須符合 `ssoproxy` 登入驗證） |
| `E2E_SSO_PASSWORD` | `0000` | SSO 測試密碼 |
| `E2E_MGR_USERNAME` | `admin` | `ssoproxymgr` 管理員帳號（未設定時回退讀取 `.env` 的 `MGR_USERNAME`） |
| `E2E_MGR_PASSWORD` | 空（必填） | `ssoproxymgr` 管理員密碼（未設定時回退讀取 `.env` 的 `MGR_PASSWORD`，兩者皆空會報錯中止） |
| `E2E_CAPTCHA_CODE` | `2468` | `captchaservice` 在 `Testing` 環境下使用的固定驗證碼 |
| `E2E_TOKEN_EXPIRY_MINUTES` | `30` | Access Token TTL（分鐘）；執行 `@slow` 自然過期測試時須設為 `1` |
| `E2E_SKIP_PREFLIGHT` | 未設定 | 選用環境變數；設為 `true` 可跳過 `e2e/global-setup.ts` 的服務連通性檢查 |

---

## 二、啟動測試環境與執行指令

### 步驟 1：啟動 E2E Docker 環境

```bash
npm run e2e:up
```

此指令實際執行 `docker compose -f docker-compose.yml -f docker-compose.e2e.yml up -d --build`，會套用以下 E2E 專用覆寫：

- `sso-poc-nginx`：掛載 `f5-config/f5-ltm.e2e.conf`，保留外部阻斷規則並將 `/captcha/api/v1/challenges` 限流放寬至 `120r/m`（`burst=60`），避免併發測試觸發 `429`。
- `sso-poc-captcha`：設定 `ASPNETCORE_ENVIRONMENT=Testing` 與 `CaptchaService__Testing__FixedCode=2468`，保留 Redis 雜湊、PNG 繪圖與一次性防重放檢查。
- `sso-poc-proxy1` / `sso-poc-proxy2`：依 `E2E_TOKEN_EXPIRY_MINUTES` 設定 `Jwe__TokenExpiryMinutes`（預設 `30` 分鐘）。

啟動後可確認容器狀態皆為 `healthy` / `running`：

```bash
docker compose ps
```

> 每次執行 Playwright 測試前，`e2e/global-setup.ts` 會自動檢查 `${E2E_TARGET1_URL}/Home/SsoLogin` 與 `${E2E_MGR_URL}/Account/Login` 是否可連線（HTTP < 500），若服務未啟動會直接顯示提示訊息。

### 步驟 2：執行測試指令總表

| 指令 | 實際執行內容 | 用途說明 |
| --- | --- | --- |
| `npm run e2e:up` | `docker compose -f docker-compose.yml -f docker-compose.e2e.yml up -d --build` | 建置並啟動 E2E Docker 測試環境 |
| `npm run e2e:down` | `docker compose -f docker-compose.yml -f docker-compose.e2e.yml down` | 停止並移除 E2E Docker 容器 |
| `npm run e2e` | `playwright test --project=parallel-chromium --project=serial-revoke --project=serial-crud` | 執行預設完整回歸測試（`E2E-TC-01` ~ `E2E-TC-22`） |
| `npm run e2e:parallel` | `playwright test --project=parallel-chromium` | 僅執行可平行測試（`E2E-TC-01` ~ `E2E-TC-19`） |
| `npm run e2e:serial` | `playwright test --project=serial-revoke --project=serial-crud` | 僅執行需串行之跨系統撤銷與後台 CRUD 測試（`E2E-TC-20` ~ `E2E-TC-22`） |
| `npm run e2e:webview` | `playwright test --project=webview-mobile` | 以 `Pixel 5` 手機模擬視窗執行 `01-sso-login-captcha` 與 `03-etreasury-flow` |
| `npm run e2e:slow` | `playwright test --project=slow-expiry` | 執行 `@slow` 自然過期測試（`E2E-TC-23`，需先將 TTL 設為 1 分鐘重啟環境） |
| `npm run e2e:ui` | `playwright test --ui` | 開啟 Playwright 互動式 UI Mode 單步除錯 |
| `npm run e2e:headed` | `playwright test --project=parallel-chromium --project=serial-revoke --project=serial-crud --headed` | 開啟真實瀏覽器視窗觀看預設回歸執行過程 |
| `npm run e2e:report` | `playwright show-report` | 啟動本機伺服器開啟 HTML 測試報告 |

#### 執行單一檔案或單一案例範例

```bash
# 只跑單一 spec 檔案
npx playwright test e2e/specs/parallel/01-sso-login-captcha.spec.ts --project=parallel-chromium

# 只跑指定編號的案例
npx playwright test -g "E2E-TC-04" --project=parallel-chromium
```

### 步驟 3：選跑 `@slow` 自然過期測試（`E2E-TC-23`）

`E2E-TC-23` 會等待 Redis Access Token 自然過期（65 秒），僅在 `E2E_TOKEN_EXPIRY_MINUTES=1` 時執行，預設為 `30` 分鐘時會自動略過。

```powershell
# PowerShell
$env:E2E_TOKEN_EXPIRY_MINUTES = '1'
npm.cmd run e2e:up
npm.cmd run e2e:slow
```

```bash
# Bash
E2E_TOKEN_EXPIRY_MINUTES=1 npm run e2e:up
E2E_TOKEN_EXPIRY_MINUTES=1 npm run e2e:slow
```

測完後建議恢復預設 30 分鐘並重啟環境，避免後續一般測試受短效期影響：

```powershell
# PowerShell
Remove-Item Env:E2E_TOKEN_EXPIRY_MINUTES -ErrorAction SilentlyContinue
npm.cmd run e2e:up
```

### 步驟 4：關閉測試環境

```bash
npm run e2e:down
```

---

## 三、Playwright Projects 與目錄結構

### Playwright Projects 分群策略

定義於 [../playwright.config.ts](../playwright.config.ts)，採多階段執行以避免共用帳號互踢或資料污染：

| Project 名稱 | 匹配測試檔案 | 執行模式 / 相依性 | 裝置與逾時 |
| --- | --- | --- | --- |
| `parallel-chromium` | `parallel/*.spec.ts` | 平行執行（`fullyParallel: true`） | Desktop Chrome / `30s` |
| `serial-revoke` | `serial/07-cross-system-revoke.spec.ts` | 串行執行，相依於 `parallel-chromium` 完成後 | Desktop Chrome / `30s` |
| `serial-crud` | `serial/08-mgr-stateful-crud.spec.ts` | 串行執行，相依於 `serial-revoke` 完成後 | Desktop Chrome / `30s` |
| `webview-mobile` | `parallel/(01-sso-login-captcha\|03-etreasury-flow).spec.ts` | 獨立選跑 | Pixel 5 / `30s` |
| `slow-expiry` | `slow/*.spec.ts` | 串行選跑 | Desktop Chrome / `120s` |

### `e2e/` 目錄結構

```text
e2e/
├── README.md                  # 本說明文件
├── global-setup.ts            # 測試前檢查 target-web1 與 ssoproxymgr 連通性
├── fixtures/                  # authSession / authHelpers / mgrPage 共用測試夾具與自動撤銷清理
├── pages/                     # Page Object Models（SsoLogin、TargetWeb1/2、Etreasury、Mgr 等）
├── specs/
│   ├── parallel/              # 可併發執行之核心功能與安全測試（E2E-TC-01 ~ 19）
│   ├── serial/                # 須依序執行之撤銷與狀態 CRUD 測試（E2E-TC-20 ~ 22）
│   └── slow/                  # 真實 Redis TTL 過期測試（E2E-TC-23）
└── utils/                     # 環境變數讀取、API Client、Cookie 操作輔助函式
```

---

## 四、各測試案例詳細說明（`E2E-TC-01` ~ `E2E-TC-23`）

### 1. 登入與驗證碼流程 — `e2e/specs/parallel/01-sso-login-captcha.spec.ts`

| 案例編號 | 測試名稱 | 測試內容與驗證重點 |
| --- | --- | --- |
| `E2E-TC-01` | 未登入重導與載入驗證碼 | 直接造訪 `test1.gd.com/`，驗證被 302 重導至 `/Home/SsoLogin?returnUrl=...`，且頁面成功載入驗證碼圖片與 `captchaId`（長度 >= 16）。 |
| `E2E-TC-02` | 點擊驗證碼圖片刷新 | 在登入頁點擊驗證碼圖片，驗證前端向後端重新請求挑戰，產生新的且不同於原本的 `captchaId`。 |
| `E2E-TC-03` | 錯誤驗證碼遭拒絕 | 輸入正確帳密但填入錯誤驗證碼 `WRNG` 送出，驗證停留在 `/Home/SsoLogin`、顯示「圖形驗證碼錯誤或已過期」，且不簽發 `sso_token` / `sso_refresh_token` Cookie。 |
| `E2E-TC-04` | 正確帳密與固定碼登入 | 使用測試帳密與 `Testing` 環境固定驗證碼（預設 `2468`）登入，驗證導回 `returnUrl`（`test1.gd.com/`）、簽發 `HttpOnly` 雙 Cookie，且目標頁正確顯示登入帳號。 |
| `E2E-TC-05` | 已消耗 `captchaId` 防重放 | 先以該 `captchaId` 搭配正確驗證碼與錯誤密碼送出一次表單（消耗該驗證碼），再用同一個 `captchaId` 搭配正確帳密重送，驗證遭一次性防重放機制拒絕且無 Cookie 簽發。 |
| `E2E-TC-06` | 正確驗證碼搭配錯誤密碼 | 輸入正確驗證碼但使用錯誤密碼登入，驗證停留在 `/Home/SsoLogin`、顯示錯誤提示且不簽發雙 Cookie。 |
| `E2E-TC-07` | 外部 `returnUrl` 正規化 | 造訪帶有外部惡意網域 `returnUrl=https://evil.example/phish` 的登入頁，驗證表單隱藏欄位 `returnUrl` 被正規化為 `/`，登入後僅導回站內首頁，防止 Open Redirect。 |

### 2. 代理轉發、白名單與登出 — `e2e/specs/parallel/02-proxy-target-webs.spec.ts`

| 案例編號 | 測試名稱 | 測試內容與驗證重點 |
| --- | --- | --- |
| `E2E-TC-08` | 轉發至 `target-web1` 與 `target-web2` | 以已登入狀態分別造訪 `test1.gd.com` 與 `test2.gd.com`，驗證 YARP 依 Host 正確轉發，且目標頁透過 `/api/Auth/Me` 正確顯示登入帳號。 |
| `E2E-TC-09` | 白名單靜態資源與健康檢查放行 | 未登入下請求 `/js/sso-login.js` 應回傳 `200`；請求 `/target-web/health` 應通過 `SsoWhitelist` 放行，不被回傳 `401` 或重導至 `/Home/SsoLogin`。 |
| `E2E-TC-10` | 登出撤銷 Session 與清除 Cookie | 於 `target-web1` 點擊登出，驗證導回 `/Home/SsoLogin`、雙 Cookie 皆被清除，且使用原 Access Token 呼叫 `/api/auth/Me` 會回傳 `401`。 |

### 3. eTreasury (`target-web3`) 整合流程 — `e2e/specs/parallel/03-etreasury-flow.spec.ts`

| 案例編號 | 測試名稱 | 測試內容與驗證重點 |
| --- | --- | --- |
| `E2E-TC-11` | 登入重導與 eTreasury 首頁載入 | 未登入造訪 `test3.gd.com/` 驗證重導至 `/Home/SsoLogin`；以已登入 Session 造訪則正常載入 `/etreasury/index` 並通過 `/etreasury/api/session/check`（`200`）。 |
| `E2E-TC-12` | 子頁面切換與彈窗操作 | 於 eTreasury 操作「證券預收款申請」彈窗送出，並依序切換至「出金申請」（`/etreasury/transfer/withdraw`）、「帳務明細」（`/etreasury/inquiry/details`）、「出入金帳號」（`/etreasury/accounts`），確認全程維持登入態不跳回登入頁。 |

### 4. Refresh Token 與無感續期 — `e2e/specs/parallel/04-refresh-token.spec.ts`

| 案例編號 | 測試名稱 | 測試內容與驗證重點 |
| --- | --- | --- |
| `E2E-TC-13` | 3B 瀏覽器行內無感續期 | 手動移除 `sso_token` 但保留 `sso_refresh_token`，重新導覽 `test1.gd.com`，驗證 Proxy 自動觸發 3B 續期並輪換簽發全新雙 Cookie，不導回登入頁。 |
| `E2E-TC-14` | AJAX 請求缺 Access Token 語意 | 移除 `sso_token` 但保留 `sso_refresh_token`，以 AJAX Header（`Accept: application/json`、`X-Requested-With: XMLHttpRequest`）呼叫 `/api/auth/Me`，驗證回傳 `401` 且錯誤碼為 `SSO-003`。 |
| `E2E-TC-15` | 竄改 Access Token 防護 | 將 `sso_token` 竄改為無效字串（即使仍保留 `sso_refresh_token`），驗證 AJAX `/api/auth/Me` 回傳 `401` + `SSO-001`，且瀏覽器導覽不觸發 3B 續期而直接導回 `/Home/SsoLogin`。 |
| `E2E-TC-16` | 顯式 `/api/auth/refresh` 與安全檢查 | 驗證三項行為：(1) Bearer 模式輪換產生新雙 Token；(2) Cookie 模式下跨站 `Origin: https://evil.example` 遭 `403` CSRF 攔截，同源請求成功且不於 Body 回傳明文 `refreshToken`；(3) 等待 11 秒超過 `RefreshGraceWindowSeconds` 後重放舊 Refresh Token，回傳 `401` 並撤銷整個 Token Family（最新 Access Token 亦同時失效）。 |

### 5. 邊緣安全邊界與標頭 — `e2e/specs/parallel/05-security-boundaries.spec.ts`

| 案例編號 | 測試名稱 | 測試內容與驗證重點 |
| --- | --- | --- |
| `E2E-TC-17` | Nginx 阻斷內部驗證碼端點 | 從外部存取 `test1.gd.com/captcha/internal/verify` 與 `/captcha/health`，驗證皆遭 Nginx 回傳 `403` 阻斷。 |
| `E2E-TC-18` | 安全回應標頭與 Cookie 屬性 | 檢查 `/Home/SsoLogin` 與代理頁回應標頭包含 `X-Frame-Options: DENY`、`Content-Security-Policy`（含 `frame-ancestors 'none'`）、`Referrer-Policy`、`Cache-Control: no-store`，且 `Server` 標頭不洩漏版本號與 `Kestrel`；確認 `sso_token` 與 `sso_refresh_token` 皆為 `HttpOnly`。 |

### 6. 管理後台認證與唯讀導覽 — `e2e/specs/parallel/06-mgr-readonly.spec.ts`

| 案例編號 | 測試名稱 | 測試內容與驗證重點 |
| --- | --- | --- |
| `E2E-TC-19` | `ssoproxymgr` 登入保護與頁面導覽 | 驗證三項行為：(1) 未登入存取 `/Token` 導向 `/Account/Login`；(2) 錯誤帳密登入失敗並顯示錯誤框；(3) 管理員登入後可正常開啟 `/`、`/Proxy`、`/Token`、`/StopIndustry`、`/BulletinBoard` 五大管理頁（HTTP < 400）。 |

### 7. 跨系統 Token 撤銷 — `e2e/specs/serial/07-cross-system-revoke.spec.ts`

| 案例編號 | 測試名稱 | 測試內容與驗證重點 |
| --- | --- | --- |
| `E2E-TC-20` | 撤銷單筆 `tokenId` 立即失效 | 建立新登入 Session 並於 `ssoproxymgr` `/Token` 頁搜尋帳號開啟明細彈窗，針對該筆新 `tokenId` 執行強制過期，驗證瀏覽器下一次重新導覽 `test1.gd.com` 立即失效並導回 `/Home/SsoLogin`。 |
| `E2E-TC-21` | 依 `idno` 強制撤銷全部 Session | 同時建立 `target-web1` 與 `target-web2` 兩組獨立 Session，於 `ssoproxymgr` `/Token` 頁依 `idno` 執行全部撤銷，驗證兩組 Browser Context 重新導覽皆同步失效導回 `/Home/SsoLogin`。 |

### 8. 管理後台有狀態 CRUD — `e2e/specs/serial/08-mgr-stateful-crud.spec.ts`

| 案例編號 | 測試名稱 | 測試內容與驗證重點 |
| --- | --- | --- |
| `E2E-TC-22` | 佈告欄新增、搜尋、編輯與刪除 | 於 `ssoproxymgr` `/BulletinBoard` 建立帶有 `[E2E]` 前綴的測試公告，搜尋確認存在後進行編輯更新與刪除驗證；`afterEach` 會自動清理所有 `[E2E]` 前綴的殘留資料。 |

### 9. 自然過期測試 (`@slow`) — `e2e/specs/slow/09-natural-token-expiry.spec.ts`

| 案例編號 | 測試名稱 | 測試內容與驗證重點 |
| --- | --- | --- |
| `E2E-TC-23` | Redis TTL 自然過期觸發 3B 續期 | 須於 `E2E_TOKEN_EXPIRY_MINUTES=1` 環境下執行（否則自動 skip）；先登入 `target-web1`，實際等待 `65` 秒待 Redis 內的 Access Token 自然過期後重新導覽頁面，驗證不跳回登入頁且自動輪換取得全新雙 Cookie。 |

---

## 五、到哪裡查看測試結果與除錯產物

依 [../playwright.config.ts](../playwright.config.ts) 設定，測試執行後的結果與除錯檔案會輸出至以下位置：

### 1. 終端機即時輸出（`list` Reporter）

執行 `npm run e2e` 時，終端機將即時列出每個測試案例的通過（`✓`）、失敗（`✘`）或略過（`-`）狀態及總耗時。

### 2. HTML 完整測試報告（`playwright-report/`）

- **檔案位置**：專案根目錄下的 `playwright-report/index.html`（已被 `.gitignore` 忽略）。
- **檢視方式**：因設定為 `open: 'never'`，測試結束不會自動彈出視窗，請執行以下指令啟動本機報告伺服器並在瀏覽器檢視（可看每個步驟耗時、請求細節與失敗截圖）：

```bash
npm run e2e:report
```

### 3. 失敗時自動保留的除錯產物（`test-results/`）

- **檔案位置**：專案根目錄下的 `test-results/<測試案例資料夾>/`（已被 `.gitignore` 忽略）。
- 只有測試**失敗**時才會保留以下產物：
    - **截圖**（`screenshot: 'only-on-failure'`）：失敗當下的畫面 PNG 檔。
    - **錄影**（`video: 'retain-on-failure'`）：`video.webm` 完整操作錄影。
    - **Trace 追蹤檔**（`trace: 'retain-on-failure'`）：`trace.zip`，內含 DOM 快照、Console 訊息與完整網路請求紀錄，可用以下指令開啟互動檢視器：

```bash
npx playwright show-trace test-results/<測試案例資料夾>/trace.zip
```

### 4. 後端容器與服務日誌

若測試失敗需追查後端原因，可檢視對應服務日誌目錄或即時容器輸出：

- 檔案日誌：`ssoproxy/logs/`、`captchaservice/logs/`、`ssoproxymgr/logs/`
- 即時容器日誌：

```bash
docker compose logs -f sso-poc-proxy1 sso-poc-proxy2 sso-poc-captcha sso-poc-mgr
```

---

## 六、常見問題排解

1. **`[E2E Global Setup] ... is unreachable`**：
   - 確認已執行 `npm run e2e:up` 且 `docker compose ps` 中各服務均為健康狀態。
   - 確認本機 `hosts` 檔已正確將 `test1.gd.com`、`test2.gd.com`、`test3.gd.com` 指向 `127.0.0.1`。
2. **`E2E_MGR_PASSWORD (or MGR_PASSWORD in .env) must be set`**：
   - 確認 `.env.e2e` 中的 `E2E_MGR_PASSWORD` 或根目錄 `.env` 中的 `MGR_PASSWORD` 已填入正確的管理員密碼。
3. **Windows PowerShell 出現 `PSSecurityException` / `UnauthorizedAccess`**：
   - 改用 `npm.cmd run e2e` 與 `npx.cmd playwright ...` 執行。
4. **`E2E-TC-23` 顯示 `skipped`**：
   - 該案例僅在 `E2E_TOKEN_EXPIRY_MINUTES=1` 時執行，請依「步驟 3：選跑 `@slow` 自然過期測試」設定環境變數並重啟容器後再執行 `npm run e2e:slow`。
