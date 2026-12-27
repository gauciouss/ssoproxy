# SSO Proxy 壓力測試計劃書 (Stress & Load Testing Plan)

> **Feature Slug：** `stress-test`  
> **版本 / 日期：** `v1.0` / `2026-12-27`  
> **狀態：** `計劃與腳本已建立 (Ready for Execution)`  
> **壓測工具：** `k6`（JS 腳本版控友善、支援 Docker 與 Air-gapped 離線單一執行檔、內建 Thresholds 與離線 HTML/JSON 報表）  
> **對應文件：**
> - 系統總覽：[../../DESIGN.md](../../DESIGN.md)
> - 正式部署規劃：[../deployment/production-deployment-plan.md](../deployment/production-deployment-plan.md)
> - Playwright E2E 案例：[./e2e-playwright-test-cases.md](./e2e-playwright-test-cases.md)
> - 驗證碼服務設計：[../sd/captcha-service-sd.md](../sd/captcha-service-sd.md)
> - Refresh Token 設計：[../sd/refresh-token-sd.md](../sd/refresh-token-sd.md)

---

## 1. 測試目標、範圍與雙軌策略 (Objectives, Scope & Dual-Track Strategy)

### 1.1 測試目標
1. 驗證系統在金融級標準穩態負載（**200~500 RPS**）下符合分層延遲 SLA 與錯誤率門檻（`< 0.1%`）。
2. 透過階梯式極限壓測（Stress / Breakpoint）定位各元件吞吐量天花板與第一瓶頸點（CPU / RAM / Redis / Nginx / Nuxt SSR）。
3. 驗證尖峰突波（Spike 3~5x）與長時間耐久（Soak 2~4h）下無記憶體洩漏、無連線池耗盡、無 Redis Key 無限堆積。
4. 驗證雙層限流（Nginx + `captchaservice`）精準回傳 `429` 且具故障隔離性（不拖垮 `ssoproxy` 代理流量）。
5. 驗證高可用容錯能力：單一 `ssoproxy` 節點下線/Drain 與 Redis Sentinel Master 故障切換符合 RTO 目標。

### 1.2 受測範圍 (In-Scope / Out-of-Scope)
* **In-Scope**：
  * 核心邊緣代理與驗證鏈（LB → `ssoproxy` YARP 轉發 + JWE AES-256-GCM 解密 + Redis 驗證 + `/api/auth/token`、`/api/auth/refresh`、`/api/auth/Me`、`/api/auth/logout`、3B 瀏覽器無感續期與 10s 寬限期併發刷新）。
  * 獨立圖形驗證碼服務（`captchaservice` PNG 產生與核銷、Nginx / Redis 雙層限流、`403` 邊界阻斷）。
  * 後端目標站端到端整合（`target-web1`、`target-web2`、`target-web3` `etreasury` Nuxt SSR 與 `/etreasury/api/session/check`）。
  * 高可用容錯演練（Proxy 單節點下線/Drain、Redis Sentinel Master 切換）。
* **Out-of-Scope**：
  * `ssoproxymgr` 控制面管理後台（CRUD、Dashboard 與批次撤銷衝擊）。
  * 正式環境生產應用程式碼異動（**本計劃採零正式碼修改原則**）。

### 1.3 雙軌環境策略
| 軌道 | 目標環境 | 用途與定位 | 帳號策略 |
| :--- | :--- | :--- | :--- |
| **Track A** | 本機 Docker Compose（[docker-compose.yml](../../docker-compose.yml) + [docker-compose.loadtest.yml](../../docker-compose.loadtest.yml)） | 壓測腳本驗證、受控 CPU/RAM 資源基準線、雙層限流驗證、本機 3 Sentinel HA 演練 | 沿用 `Y789000130` 預簽多筆獨立 Token/Family（需留意 Redis Hot-Key 效應） |
| **Track B** | 預備 / 正式 Air-gapped 環境（F5 BIG-IP LTM + 2+ App Nodes + 3 節點 Redis Sentinel HA） | 上線前正式容量驗收、F5 連線池/SNAT/Persistence 實測、HA 演練 | 透過外部 CSV（[users.example.csv](../../loadtest/data/users.example.csv)）注入多組獨立 `idno` 帳號 |

---

## 2. 受測拓撲與已知效能風險盤點 (Topology & Known Bottlenecks)

```mermaid
flowchart LR
    K6["k6 Load Generator<br/>(Docker Runner / Offline Binary)"] -->|"HTTP :80 (Track A)<br/>HTTPS :443 (Track B)"| LB["Nginx LB / F5 BIG-IP LTM<br/>(Keepalive / Rate Limit / 403 Block)"]
    LB -->|"sso_proxy_pool"| P1["ssoproxy Node 1 (:8080)<br/>2 vCPU / 1GB"]
    LB -->|"sso_proxy_pool"| P2["ssoproxy Node 2 (:8080)<br/>2 vCPU / 1GB"]
    LB -->|"captcha_service_pool"| CAP["captchaservice (:8080)<br/>1 vCPU / 512MB"]
    P1 -->|"Internal Verify"| CAP
    P2 -->|"Internal Verify"| CAP
    P1 --> R["Redis Master / Replica<br/>+ 3 Sentinels (Quorum=2)"]
    P2 --> R
    CAP --> R
    P1 --> W1["target-web1 / target-web2"]
    P2 --> W1
    P1 --> W3["etreasury (Nuxt SSR)<br/>2 vCPU / 1GB"]
    P2 --> W3
```

### 已知效能風險與量測注意事項
1. **單一帳號 `Y789000130` Hot-Key 風險**：[LoginService.cs](../../ssoproxy/Services/Auth/LoginService.cs) 目前僅接受 `Y789000130`（及管理員帳號），且 [TokenService.cs](../../ssoproxy/Services/Auth/TokenService.cs) 會將同一 `idno` 的所有活躍 Token/Family 寫入 `ssoproxy:tokens:idno:Y789000130` 與 `ssoproxy:refresh:idno:Y789000130`。Track A 本機壓測時該 Redis Set 會成為人為熱點；**正式容量結論必須以 Track B 多帳號 CSV 實測為準**。
2. **JWE AES-256-GCM 加解密與 HKDF**：每次請求皆於 `ssoproxy` 執行認證解密與 Redis 查驗，CPU 使用率為單節點擴展的關鍵指標。
3. **Refresh 10s 寬限期併發**：併發重送相同 Refresh Token 時，會走寬限期加密快取重試（最多 3 次 × 30ms）；需觀察 `02-auth-refresh.js` 中 3C 併發情境的 P95 延遲。
4. **Captcha PNG 繪圖與雙層限流**：繪圖屬 CPU 密集操作；預設限流（Nginx `10r/m`、Captcha `30/min IP` & `300/min AppId`）會遮蔽容量天花板，因此必須區分「限流驗證模式」與「純容量模式」。
5. **Nginx / F5 Keepalive 與 OS 檔案描述子**：壓測端與 Proxy 端必須開啟 HTTP Keepalive（已於 [f5-ltm.loadtest.conf](../../f5-config/f5-ltm.loadtest.conf) 配置 `keepalive 64;`）；Linux 正式主機須依 [production-deployment-plan.md](../deployment/production-deployment-plan.md) 確認 `LimitNOFILE=65536`。
6. **eTreasury Nuxt SSR**：SSR 頁面渲染開銷高於靜態 `target-web1/2` 轉發，已獨立分層設定 `P95 < 500ms` 門檻。
7. **Token TTL 與 Soak 耐久測試**：預設 Access Token TTL 為 30 分鐘；[06-mixed-workload.js](../../loadtest/k6/scenarios/06-mixed-workload.js) 已內建 VU-local 過期自動重簽機制，也可透過 `LOADTEST_TOKEN_EXPIRY_MINUTES` 調整。

---

## 3. 壓測場景與追溯矩陣 (Scenarios & Profiles)

### 3.1 場景案例清單（`PERF-TC-01` ~ `PERF-TC-14`）
| 案例編號 | 腳本檔案 | Profile | 對應模式 | 測試內容與目標 |
| :--- | :--- | :--- | :--- | :--- |
| `PERF-TC-01` | [01-proxy-yarp.js](../../loadtest/k6/scenarios/01-proxy-yarp.js) | `smoke` / `load` | 容量模式 | 獨立壓測 YARP 轉發（35% `web1`、30% `web2`、25% `/api/auth/Me`、5% 白名單、5% 未認證 `302`） |
| `PERF-TC-02` | [02-auth-refresh.js](../../loadtest/k6/scenarios/02-auth-refresh.js) | `load` | 容量模式 | 登入 → Me → 50% Bearer 輪換 / 30% 3B 無感續期 / 20% 併發 10s 寬限期刷新 → 登出清理 |
| `PERF-TC-03` | [03-captcha-capacity.js](../../loadtest/k6/scenarios/03-captcha-capacity.js) | `load` / `stress` | 容量模式 | 80% PNG 驗證碼產生 + 20% 完整瀏覽器 `SsoLogin`（CSRF + 核銷 + 登出） |
| `PERF-TC-04` | [04-captcha-ratelimit.js](../../loadtest/k6/scenarios/04-captcha-ratelimit.js) | 專屬雙場景 | **預設正式限流** | 驗證超限精準回傳 `429`、內部 `/captcha/internal/*` 與 `/captcha/health` 維持 `403`，且同步代理流量零降級 |
| `PERF-TC-05` | [05-etreasury-ssr.js](../../loadtest/k6/scenarios/05-etreasury-ssr.js) | `load` / `stress` | 容量模式 | 70% `/etreasury/index` Nuxt SSR 頁面 + 30% `/etreasury/api/session/check` |
| `PERF-TC-06` | [06-mixed-workload.js](../../loadtest/k6/scenarios/06-mixed-workload.js) | `load` | 容量模式 | 穩態基準混合流量（60/20/10/5/5 配比，預設 200 RPS 持續 10m） |
| `PERF-TC-07` | [06-mixed-workload.js](../../loadtest/k6/scenarios/06-mixed-workload.js) | `stress` | 容量模式 | 階梯加壓（`0.5x → 1x → 2x → 3x → 4x → 5x` `TARGET_RPS`，每階 2m），定位 Breakpoint |
| `PERF-TC-08` | [06-mixed-workload.js](../../loadtest/k6/scenarios/06-mixed-workload.js) | `spike` | 容量模式 | 突波衝擊（`0.5x` 基準 → 20s 拉升至 `4x` 維持 1m → 2m 回穩觀察） |
| `PERF-TC-09` | [06-mixed-workload.js](../../loadtest/k6/scenarios/06-mixed-workload.js) | `soak` | 容量模式 | 長時間耐久（`0.6x` 持續 2h，可調 `DURATION=4h`），偵測 RAM/FD/Redis Key 洩漏 |
| `PERF-TC-10` | [06-mixed-workload.js](../../loadtest/k6/scenarios/06-mixed-workload.js) + [chaos-proxy-failover.sh](../../loadtest/scripts/chaos-proxy-failover.sh) | `chaos` | HA 演練 | 穩態 `0.75x` 負載下停止 `sso-poc-proxy-1` 45s 後恢復，驗證自動導流與健康回補 |
| `PERF-TC-11` | [06-mixed-workload.js](../../loadtest/k6/scenarios/06-mixed-workload.js) + [chaos-redis-failover.sh](../../loadtest/scripts/chaos-redis-failover.sh) | `chaos` | HA 演練 | 穩態 `0.75x` 負載下停止現任 Redis Master，驗證 3 節點 Sentinel 自動切換與 RTO `< 15s` |
| `PERF-TC-12` | [06-mixed-workload.js](../../loadtest/k6/scenarios/06-mixed-workload.js) | `load` (`ENABLE_BROWSER_LOGIN=true`) | 容量模式 | 混合流量中之 5% 登入週期改走真實瀏覽器 `SsoLogin` + CAPTCHA 核銷流程 |
| `PERF-TC-13` | Track B F5 + [06-mixed-workload.js](../../loadtest/k6/scenarios/06-mixed-workload.js) | `load` (`USERS_CSV`) | 正式驗收 | 預備/正式環境多帳號 CSV 排除 Hot-Key 後之 200~500 RPS 基準驗收 |
| `PERF-TC-14` | Track B F5 + [04-captcha-ratelimit.js](../../loadtest/k6/scenarios/04-captcha-ratelimit.js) | 專屬雙場景 | 正式驗收 | 正式 F5 邊界 `403` 封鎖與限流隔離驗收 |
| `PERF-TC-15` | [07-single-container-capacity.js](../../loadtest/k6/scenarios/07-single-container-capacity.js) + [run-single-capacity.sh](../../loadtest/scripts/run-single-capacity.sh) | 逐階掃描 | 容量模式（規格參數化） | 直接量測單一 `ssoproxy` container（可參數化 `--cpus` / `--mem`）在 `P95 ≤ 100ms` 且錯誤率 `≤ 0.1%` 條件下之最大穩定 RPS 與 Breakpoint |

### 3.2 綜合混合流量配比（`06-mixed-workload.js`）
| 流量類別 | 佔比 | 對應端點與操作 |
| :--- | :--- | :--- |
| 核心 YARP 轉發與身分查詢 | **60%** | `GET test1.gd.com/`、`GET test2.gd.com/`、`GET /api/auth/Me`（平均分配） |
| eTreasury Nuxt SSR | **20%** | `GET test3.gd.com/etreasury/index`、`GET test3.gd.com/etreasury/api/session/check` |
| Refresh 輪換與 3B 無感續期 | **10%** | 6% Bearer Refresh 輪換 + 4% 3B 瀏覽器整頁無感續期（獨立 Token 避免互搶） |
| 完整登入 / 登出週期 | **5%** | 預設 `POST /api/auth/token` → `Me` → `logout`（可設 `ENABLE_BROWSER_LOGIN=true` 改走完整表單登入） |
| 白名單與未認證攔截 | **5%** | 3% `/target-web/health` 放行、1% 未認證網頁 `302`、1% 未認證 API `401` |

---

## 4. 分層 SLA 驗收門檻與 Go/No-Go 準則 (SLA Thresholds)

| 指標分類 | k6 Threshold 表達式 | 驗收標準 | 備註 |
| :--- | :--- | :--- | :--- |
| 邊緣代理轉發 (`target-web1/2`) 與 `/api/auth/Me` | `http_req_duration{endpoint:proxy}` | `P95 < 100ms`、`P99 < 250ms` | 核心邊緣防禦路徑 |
| Auth API（登入 / 登出） | `http_req_duration{endpoint:auth}` | `P95 < 200ms` | 含 JWE 簽發與 Redis 寫入 |
| Refresh API（輪換 / 3B / 併發寬限期） | `http_req_duration{endpoint:refresh}` | `P95 < 200ms` | 含原子輪換與寬限期讀取 |
| Captcha PNG 產生 | `http_req_duration{endpoint:captcha}` | `P95 < 300ms` | 繪圖屬 CPU 密集操作 |
| eTreasury Nuxt SSR & Session Check | `http_req_duration{endpoint:etreasury}` | `P95 < 500ms` | 含 SSR 頁面渲染開銷 |
| 穩態整體非預期錯誤率 | `http_req_failed` | `< 0.1%`（`rate<0.001`） | 預期之 `302`/`401`/`403`/`429` 已透過 `expectedStatuses` 排除 |
| 雙層限流與邊界防護 | `captcha_429_count`、`internal_block_403_rate` | `429 > 0`、`403 == 100%` | 僅於 `04-captcha-ratelimit.js` 檢核 |
| HA：單一 `ssoproxy` 節點下線/Drain | `http_req_failed`（`chaos`） | 10s 內自動切換、期間錯誤率 `< 0.5%` | `max_fails=2 fail_timeout=5s` |
| HA：Redis Master 故障切換 | [chaos-redis-failover.sh](../../loadtest/scripts/chaos-redis-failover.sh) | **RTO `< 15s`**、服務免重啟自動恢復 | 3 節點 Sentinel `Quorum=2` |

> **Go / No-Go 判定**：Track B 預備/正式環境執行 `PERF-TC-13`、`PERF-TC-14` 與兩項 HA 演練（`PERF-TC-10`、`PERF-TC-11`）全數達標，且 Soak 期間記憶體曲線平穩無持續爬升、NLog 無 `[SSO_GLOBAL_ERROR]` / `99-999` 異常，方可核准上線。

---

## 5. 測試資料與雙模式限流隔離策略 (Test Data & Rate-Limit Isolation)

### 5.1 雙模式分離
* **模式一：限流驗證模式（預設正式設定）**
  * 使用原始 [docker-compose.yml](../../docker-compose.yml)（**勿掛載** `docker-compose.loadtest.yml`），保留 Nginx `10r/m (burst=10)` 與 Captcha `30/min IP`、`300/min AppId`。
  * 僅執行 `npm run load:ratelimit`（內含 `--no-deps`，避免覆寫既有容器設定）。
* **模式二：純容量壓測模式（Loadtest Override）**
  * 使用 `docker compose -f docker-compose.yml -f docker-compose.loadtest.yml up -d --build`（即 `npm run load:up`）。
  * 放寬 Nginx 與 Captcha 雙層限流、啟用 `ASPNETCORE_ENVIRONMENT=Testing` 固定驗證碼（預設 `2468`）、沿用基底 [docker-compose.yml](../../docker-compose.yml) 之 3 節點 Sentinel HA（Quorum=2）、設定容器 CPU/RAM 上限並開啟內網 `/nginx_status`。
  * **嚴禁將 `f5-ltm.loadtest.conf` 或 `docker-compose.loadtest.yml` 部署至正式環境。**

### 5.2 多帳號 CSV 格式
於 Track B 複製 [users.example.csv](../../loadtest/data/users.example.csv) 為 `loadtest/data/users.csv`（切勿將真實密碼提交至版控），執行時帶入環境變數 `USERS_CSV=/loadtest/data/users.csv`：
```csv
username,password
LOADTEST001,YourTestPasswordHere
LOADTEST002,YourTestPasswordHere
```

---

## 6. 雙軌執行 SOP (Execution Guide)

### 6.1 Track A：本機 Docker Compose 執行步驟

```bash
# Step 1: 啟動壓測專用堆疊（含 3 Sentinel、CPU/RAM 上限、放寬限流與 Keepalive）
npm run load:up

# Step 2: 另開終端機啟動輕量監控採集（結束時 Ctrl+C 會自動產生 nlog-summary.txt）
./loadtest/scripts/collect-metrics.sh --interval 5

# Step 3: 快速 Smoke Dry-Run（驗證腳本與連線暢通）
docker compose -f docker-compose.yml -f docker-compose.loadtest.yml --profile runner run --rm \
  -e PROFILE=smoke -e TARGET_RPS=5 -e DURATION=30s \
  k6 run /loadtest/k6/scenarios/06-mixed-workload.js

# Step 4: 執行各元件獨立壓測與綜合場景
npm run load:proxy       # PERF-TC-01
npm run load:auth        # PERF-TC-02
npm run load:captcha     # PERF-TC-03
npm run load:etreasury   # PERF-TC-05
npm run load:mixed       # PERF-TC-06 (Load)
npm run load:stress      # PERF-TC-07 (Stress / Breakpoint)
npm run load:spike       # PERF-TC-08 (Spike)
npm run load:soak        # PERF-TC-09 (Soak 2h)

# 結束並清理壓測環境
npm run load:down
```

**執行雙層限流驗證（`PERF-TC-04`）：**
```bash
# 必須使用「預設正式限流」堆疊，切勿掛載 docker-compose.loadtest.yml
docker compose up -d --build
npm run load:ratelimit
```

### 6.1.1 單一 `ssoproxy` Container 極限容量掃描（`PERF-TC-15`，規格參數化）

此模式會將流量 100% 集中至單一 `sso-poc-proxy-1` container，以獨立階梯逐階統計 `P50 / P90 / P95 / P99 / Actual RPS / Error%`，並於終端機與 HTML 報表最上方直接輸出結論：「在 `P95 ≤ 100ms` 且錯誤率 `≤ 0.1%` 條件下，最大穩定消化量為 `XXX req/s`」：

```bash
# 預設 2 vCPU / 1024m（直連 sso-poc-proxy1:8080，排除 LB 干擾）
npm run load:single-capacity:2c1g

# 測試 1 vCPU / 512m 規格
npm run load:single-capacity:1c512m

# 自訂規格、階梯、負載組成與經過 Nginx LB（自動暫停 proxy-2 並於結束後自動恢復）
./loadtest/scripts/run-single-capacity.sh \
  --cpus 1.5 \
  --mem 768m \
  --mode lb \
  --steps 100,200,300,400,500,600,800 \
  --step-duration 45s \
  --sla-p95 100 \
  --workload proxy_and_me
```

* **可用參數**：`--cpus`、`--mem`、`--mode (direct|lb)`、`--steps`、`--step-duration`、`--step-cooldown`、`--sla-p95`、`--sla-err`、`--workload (proxy_and_me|proxy_only|me_only)`、`--token-pool`、`--skip-recreate`。
* **環境變數覆寫**：[docker-compose.loadtest.yml](../../docker-compose.loadtest.yml) 亦已將各服務 CPU/RAM 配額參數化（`LOADTEST_PROXY_CPUS`、`LOADTEST_PROXY_MEM`、`LOADTEST_NGINX_CPUS`、`LOADTEST_REDIS_CPUS` 等）。
* **Track B 單節點驗收**：於 F5 暫時僅保留 1 台 App Node Online，並執行 `k6 run -e SINGLE_TARGET_MODE=lb -e PROXY_CPUS=4.0 -e PROXY_MEM=4096m -e USERS_CSV=./users.csv loadtest/k6/scenarios/07-single-container-capacity.js`。
* **報表判讀**：開啟 `loadtest/reports/single-<cpus>c-<mem>-<mode>-<ts>-07-single-container-capacity-report.html`，頂端 Verdict 卡片會直接顯示「最大穩定消化量（綠底列）」與「首個瓶頸階梯（紅底列）」；若階梯全數通過，請調高 `--steps` 繼續探索上限。

### 6.2 Track B：預備 / 正式 Air-gapped 環境執行步驟
1. **離線工具準備**：於可連網工作站下載對應架構（Linux amd64）之 `k6` 單一執行檔或 `docker save grafana/k6:latest -o k6.tar`，透過核准管道匯入壓測發射機（切勿直接裝於 App Node）。
2. **維護窗口與安全檢核**：
   * [ ] 確認已通知監控/SOC 團隊壓測來源 IP 與時間窗口。
   * [ ] 確認正式環境 **未** 啟用 `ASPNETCORE_ENVIRONMENT=Testing` 固定驗證碼。
   * [ ] 確認已準備多帳號 `users.csv`（避免 `Y789000130` Hot-Key）。
   * [ ] 確認壓測結束後所有測試帳號之 Token 已由 `teardown()` 登出清理。
3. **執行指令範例**：
```bash
k6 run \
  -e BASE_URL_WEB1=https://app1.company.com \
  -e BASE_URL_WEB2=https://app2.company.com \
  -e BASE_URL_WEB3=https://etreasury.company.com \
  -e USERS_CSV=./users.csv \
  -e PROFILE=load \
  -e TARGET_RPS=200 \
  -e TOKEN_POOL_SIZE=100 \
  loadtest/k6/scenarios/06-mixed-workload.js
```

---

## 7. 輕量觀測指標與瓶頸診斷手冊 (Observability & Troubleshooting)

### 7.1 報表與採集產出物
* **k6 離線 HTML / JSON 報表**：自動輸出至 `loadtest/reports/<prefix>-<scenario>-report.html` 與 `-summary.json`（純內嵌 CSS，無外部 CDN 依賴，支援離線檢視）。
* **系統資源採集（[collect-metrics.sh](../../loadtest/scripts/collect-metrics.sh)）**：
  * `docker-stats.csv`：各容器 CPU%、RAM、NetIO、PIDs。
  * `redis-info.csv`：`role`、`connected_clients`、`used_memory_human`、`instantaneous_ops_per_sec`、`keyspace_hits/misses`、`db0_keys`。
  * `nginx-status.csv`：`active_connections`、`reading`、`writing`、`waiting`。
  * `nlog-summary.txt`（由 [summarize-logs.sh](../../loadtest/scripts/summarize-logs.sh) 產出）：統計 `[SSO_AUTH_SUCCESS]`、`[SSO_AUTH_FAIL]`、`[SSO_TOKEN_EXPIRED]`、`[SSO_MIDDLEWARE_AUTO_REFRESH]`、`[SSO_REFRESH_FAIL]`、`[SSO_GLOBAL_ERROR]`、`SSO-001/003/004/005`、`99-999` 與 `CAPTCHA_RATE_LIMITED`。

### 7.2 常見瓶頸異常判讀表
| 異常現象 | 優先檢查指標 | 可能原因與處置方向 |
| :--- | :--- | :--- |
| `proxy` P95 飆升且 `ssoproxy` CPU > 85% | `docker-stats.csv` CPU%、NLog 執行耗時 | JWE 加解密或大量 regex 白名單比對；評估水平擴充 Proxy 節點 |
| `proxy` 與 `auth` 同步變慢且 Redis CPU 飽和 | `redis-info.csv` `ops_per_sec` / `used_memory` | Track A 單一帳號 Hot-Key、大量 `SMEMBERS` / `SREM` 或網路 RTT 過高；改以 Track B 多帳號重測 |
| `http_req_failed` 出現連線重設 / timeout | `nginx-status.csv` `active` / `waiting`、OS `ss -s` | Keepalive 未生效或 `LimitNOFILE` / 暫時埠耗盡 |
| `soak` 記憶體或 `db0_keys` 持續線性上升 | `docker-stats.csv` RAM、`redis-info.csv` `db0_keys` | 檢查 Token/Refresh TTL 是否失效或 `ssoproxy:tokens:active_idnos` 殘留 |
| `02-auth-refresh` 3C 併發刷新失敗 | NLog `[SSO_REFRESH_FAIL]` / `SSO-004` / `SSO-005` | 確認 `Jwe:RefreshGraceWindowSeconds` 與 Redis 原子 Lua 腳本延遲 |
| `etreasury` P95 超過 500ms 但 `proxy` 正常 | `docker-stats.csv` `etreasury` CPU/RAM | 瓶頸在 Nuxt SSR Node.js 單執行緒，需橫向擴展 `etreasury` 副本數 |

---

## 8. 高可用容錯演練 SOP (HA Failover Drills)

### 8.1 單一 `ssoproxy` 節點下線 / Drain（`PERF-TC-10`）
```bash
# 終端機 1：啟動 5 分鐘穩態負載
npm run load:chaos

# 終端機 2：執行 Proxy 故障注入（預設預熱 30s → 停止 proxy-1 45s → 自動拉起並確認健康）
./loadtest/scripts/chaos-proxy-failover.sh
```
* **Track B 補充**：於 F5 BIG-IP 將 `App Node 1` 設為 `Forced Offline`（觀察 Active 連線 Drain 30s），確認 `App Node 2` 接手無 5xx 暴增，再恢復上線。

### 8.2 Redis Sentinel Master 故障切換（`PERF-TC-11`）
```bash
# 終端機 1：啟動 5 分鐘穩態負載
npm run load:chaos

# 終端機 2：自動偵測現任 Master → 停止該容器 → 輪詢 Sentinel 計算 RTO → 重啟原 Master 確認降級為 slave
./loadtest/scripts/chaos-redis-failover.sh
```
* **預期結果**：3 節點 Sentinel（Quorum=2）於 **15 秒內** 完成新 Master 選舉與切換；`ssoproxy` 與 `captchaservice` **無須重啟** 自動恢復；原 Master 重啟後 `role=slave`。

---

## 9. 壓測實測紀錄表範本 (Execution Log)

> 以下欄位待實際執行 Track A / Track B 壓測後回填，並附上對應 HTML/JSON 報表摘要。

| 執行日期 | 軌道 / 環境 | 案例編號 | Target RPS | 實際 RPS | P95 / P99 | 錯誤率 | 關鍵資源峰值 (CPU/RAM/Redis) | 結果 (Pass/Fail) | 備註 / 瓶頸觀察 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `YYYY-MM-DD` | Track A (Docker) | `PERF-TC-01` | `200` | — | — | — | — | ⬜ | |
| `YYYY-MM-DD` | Track A (Docker) | `PERF-TC-02` | `100` | — | — | — | — | ⬜ | |
| `YYYY-MM-DD` | Track A (Docker) | `PERF-TC-03` | `50` | — | — | — | — | ⬜ | |
| `YYYY-MM-DD` | Track A (Default) | `PERF-TC-04` | `2` / `50` | — | — | — | — | ⬜ | 確認 `429` 觸發與 `403` 隔離 |
| `YYYY-MM-DD` | Track A (Docker) | `PERF-TC-05` | `50` | — | — | — | — | ⬜ | |
| `YYYY-MM-DD` | Track A (Docker) | `PERF-TC-06` | `200` | — | — | — | — | ⬜ | 含 Hot-Key 觀察 |
| `YYYY-MM-DD` | Track A (Docker) | `PERF-TC-07` | `200→1000` | — | — | — | — | ⬜ | 記錄 Breakpoint RPS |
| `YYYY-MM-DD` | Track A (Docker) | `PERF-TC-08` | `100→800` | — | — | — | — | ⬜ | |
| `YYYY-MM-DD` | Track A (Docker) | `PERF-TC-09` | `120` (2h) | — | — | — | — | ⬜ | |
| `YYYY-MM-DD` | Track A (Docker) | `PERF-TC-10` | `150` | — | — | — | — | ⬜ | 切換耗時 / 期間錯誤率 |
| `YYYY-MM-DD` | Track A (Docker) | `PERF-TC-11` | `150` | — | — | — | — | ⬜ | Redis RTO 秒數 |
| `YYYY-MM-DD` | Track B (Staging/Prod) | `PERF-TC-13` | `200~500` | — | — | — | — | ⬜ | 多帳號 CSV 正式驗收 |
| `YYYY-MM-DD` | Track B (Staging/Prod) | `PERF-TC-14` | — | — | — | — | — | ⬜ | 正式 F5 限流隔離驗收 |
| `YYYY-MM-DD` | Track A (1c/512m) | `PERF-TC-15` | `50→1000` | — | — | — | — | ⬜ | 單一 container P95 ≤ 100ms 最大 RPS |
| `YYYY-MM-DD` | Track A (2c/1024m) | `PERF-TC-15` | `50→1000` | — | — | — | — | ⬜ | 單一 container P95 ≤ 100ms 最大 RPS |
