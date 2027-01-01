# SSO Proxy 正式環境部署規劃書與方案比較報告

> **文件狀態**：Draft（待團隊審閱確認後，再據此產出 `deploy/` 實際組態範本與部署腳本）  
> **適用範圍**：`ssoproxy` + `captchaservice`（對外邊界雙服務；`ssoproxymgr` 不納入本次部署）  
> **技術基準**：.NET 10.0（`net10.0`）、YARP 2.3.0、StackExchange.Redis 3.5.0、Microsoft.Data.SqlClient 8.0.0、NLog 6.x

---

## 1. 決策共識總表（Design Decisions Summary）

以下為本次正式環境部署架構的已確認決策，後續所有設定檔與部署腳本均以此為準：

| 決策維度 | 已確認決策 | 關鍵架構影響 |
| :--- | :--- | :--- |
| **部署平台方案** | 同時規劃並比較 **方案 A（地端 Linux + Docker Compose 離線部署）** 與 **方案 B（地端 VM 原生 .NET 10 Binary：B1 Linux `systemd` / B2 Windows `IIS`）** | 團隊審閱本報告後決定最終落地方案（或雙軌交付） |
| **Kubernetes（K8s）評估** | 短期內不導入（NO-GO）；待符合規模、基礎設施與程式碼改造四項門檻後再分階段評估 | 詳見 [ADR-0001](../adr/0001-defer-kubernetes-adoption.md) |
| **本次服務範圍** | 僅部署對外邊界雙服務：`ssoproxy` + `captchaservice`（排除 `ssoproxymgr`、`target-web1/2/3`） | `ssoproxy` 仍依賴 MSSQL 載入 YARP 路由；`/api/Mgr/*` 須由 F5 嚴格對外封鎖 |
| **主機拓樸** | 多台 Active-Active 應用主機（至少 2 台），**同機併跑 `ssoproxy`（Port `8080`）與 `captchaservice`（Port `8081`）**，前端由企業 F5 BIG-IP LTM 分為兩個 Pool 負載平衡 | 同機內部驗證走本機低延遲網路；F5 兩個 Pool 指向相同主機群組的不同 Port |
| **網路隔離模式** | **完全無外網（Air-gapped）** | 方案 A 採離線 `docker save/load` 搬運映像檔；方案 B 採離線套件／Self-Contained 或離線安裝 `.NET 10 Runtime/Hosting Bundle` |
| **TLS 傳輸架構** | **F5 終止對外 HTTPS（443）**；F5 → 後端主機走隔離內網 HTTP（8080/8081），搭配 `X-Forwarded-Proto: https` 與嚴格 `TrustedProxies` | 需確保 F5 覆寫外部不可信 `X-Forwarded-For` 並正確帶入 `X-Forwarded-Proto` |
| **網域與 Cookie 策略** | **多子網域共用 SSO 登入態**（例如 `app1.company.com`、`app2.company.com`） | 設定 `SsoCookieDomain=.company.com`、`UseHostPrefixCookie=false`、`RequireSecureCookie=true`、`EnableHttpsEnforcement=true` |
| **資料庫（MSSQL）** | 使用既有企業 MSSQL；第一階段暫採 `Encrypt=True;TrustServerCertificate=True`，後續補齊受信任憑證升級 | 保留 Phase 2 升級 `TrustServerCertificate=False` + 企業 Root CA 之切換步驟 |
| **快取（Redis HA）** | **納入本次自建 3 節點 Redis Sentinel HA 叢集**；第一階段內網採強密碼驗證（無 TLS），後續補齊憑證升級 | 修正 PoC 僅 2 個 Sentinel 無法容錯之問題，至少 3 個 Sentinel 達成 Quorum=2 |
| **DataProtection 金鑰** | 過渡期採 **F5 Cookie Persistence（Sticky Session）+ 各節點手動同步初始金鑰（搭配 X.509 憑證靜態加密）** | 後續於程式碼升級改採 `PersistKeysToStackExchangeRedis` 即可解除 Sticky Session |
| **機密管理** | 主機受控設定檔（Linux `.env` `chmod 600` / Windows ACL 限縮，絕不進 Git）+ 企業密碼保險庫人工領取與定期輪替 | 無須修改程式碼即可原生支援組態注入 |
| **日誌與監控** | 本機 JSON 檔案日誌（`Info` 等級、關閉 `plainFile` 與 `Trace`、設定檔案大小/天數自動輪替），暫不接 ELK/SIEM | 預留 Filebeat 掛載讀取路徑，未來無痛接入 ELK/SIEM |
| **`/api/Mgr/*` 路由維運** | F5 外部全面封鎖 `/api/Mgr/*`；僅開放內網特定管理主機 IP（OS 防火牆 + `BypassIP`）呼叫熱更新 | 確保外部無法存取管理端點，同時保留內網自動化／獨立 `ssoproxymgr` 熱發布能力 |
| **本次交付邊界** | 本階段專注於**部署架構、組態範本與維運手冊**，不修改既有業務邏輯程式碼，但明確列出**上線前必解程式碼阻斷清單** | 詳見第 7 節 P0/P1/P2 清單 |

---

## 2. 整體正式環境架構拓樸（Production Topology）

### 2.1 邏輯與網路拓樸圖

```mermaid
flowchart TB
    Client["使用者瀏覽器 / App Webview<br/>https://app1.company.com<br/>https://app2.company.com"]

    subgraph DMZ_Edge["網路邊界（F5 BIG-IP LTM）"]
        F5_VS["External Virtual Server (:443 HTTPS)<br/>TLS Termination / HSTS<br/>封鎖: /api/Mgr/*, /captcha/internal/*, /captcha/health, /health<br/>限流: /captcha/api/v1/challenges"]
        Pool_SSO["F5 Pool: ssoproxy_pool<br/>Cookie Persistence + /health 探測"]
        Pool_Cap["F5 Pool: captcha_service_pool<br/>Round Robin + /health 探測"]
    end

    subgraph App_Zone["應用區（Active-Active Linux / Windows VMs，至少 2 台）"]
        subgraph VM1["App Node 1 (e.g. 10.x.1.11)"]
            SSO1["ssoproxy (:8080)"]
            CAP1["captchaservice (:8081)"]
            SSO1 -->|"本機內部驗證 (API Key)<br/>/internal/v1/challenges/verify"| CAP1
        end
        subgraph VM2["App Node 2 (e.g. 10.x.1.12)"]
            SSO2["ssoproxy (:8080)"]
            CAP2["captchaservice (:8081)"]
            SSO2 -->|"本機內部驗證 (API Key)<br/>/internal/v1/challenges/verify"| CAP2
        end
    end

    subgraph Mgmt_Zone["內網管理區"]
        AdminHost["獨立 ssoproxymgr / 維運跳板機<br/>(固定管理 IP)"]
    end

    subgraph Data_Zone["資料與快取區（隔離內網）"]
        subgraph Redis_HA["自建 Redis Sentinel HA（3 台 Linux VM）"]
            R_M["Redis Node 1<br/>Master :6379 + Sentinel 1 :26379"]
            R_S["Redis Node 2<br/>Replica :6379 + Sentinel 2 :26379"]
            R_A["Redis Node 3 (Witness/Replica)<br/>Sentinel 3 :26379 (+ 可選 Replica)"]
            R_M <--> R_S
        end
        MSSQL[("既有企業 MSSQL Server<br/>(:1433, Encrypt=True)")]
    end

    subgraph Backend_Zone["後端業務系統區"]
        TargetWeb["Target Web Services<br/>(信任 X-User-Info，已剝離 Authorization)"]
    end

    Client -->|"HTTPS :443"| F5_VS
    F5_VS -->|"/"| Pool_SSO
    F5_VS -->|"/captcha/api/v1/challenges"| Pool_Cap

    Pool_SSO -->|"HTTP :8080<br/>X-Forwarded-Proto: https"| SSO1
    Pool_SSO -->|"HTTP :8080<br/>X-Forwarded-Proto: https"| SSO2
    Pool_Cap -->|"HTTP :8081<br/>X-Forwarded-For"| CAP1
    Pool_Cap -->|"HTTP :8081<br/>X-Forwarded-For"| CAP2

    AdminHost -->|"HTTP :8080 /api/Mgr/*<br/>(OS 防火牆 + BypassIP 白名單)"| SSO1
    AdminHost -->|"HTTP :8080 /api/Mgr/*<br/>(OS 防火牆 + BypassIP 白名單)"| SSO2

    SSO1 & SSO2 -->|"TCP :26379 / :6379"| Redis_HA
    CAP1 & CAP2 -->|"TCP :26379 / :6379"| Redis_HA
    SSO1 & SSO2 -->|"TCP :1433"| MSSQL
    SSO1 & SSO2 -->|"YARP 轉發"| TargetWeb
```

> [!IMPORTANT]
> **內部驗證碼呼叫路徑設計（`CaptchaService:InternalBaseUrl`）**：
> - **預設建議（同機低延遲）**：每台 App Node 上的 `ssoproxy` 直接呼叫同機 `captchaservice`（方案 A 走內部 Docker Network `http://captchaservice:8080`；方案 B 走 `http://127.0.0.1:8081`）。若某台 VM 的 `captchaservice` 異常，需於維運 SOP 同步將該台 VM 自 F5 `ssoproxy_pool` 下線，或改採下列高可用替代方式。
> - **進階高可用（經內部 F5 VIP）**：若希望單台 `captchaservice` 重啟時不影響同機 `ssoproxy` 登入驗證，可於 F5 建立「**僅限 App Node 內網存取**」的 Internal VIP 指向 `captcha_service_pool`，將 `InternalBaseUrl` 改指該 Internal VIP。

### 2.2 防火牆與埠號白名單矩陣（Firewall Port Matrix）

| 來源（Source） | 目的（Destination） | 協定 / Port | 用途說明 | 備註 |
| :--- | :--- | :--- | :--- | :--- |
| Internet / 企業用戶 | F5 External VIP | TCP `443`（及 `80` 轉 `443`） | 對外 HTTPS 入口 | F5 強制 301 轉址至 HTTPS |
| F5 Self-IP / SNAT Pool | App Node 1..N | TCP `8080` | 轉發至 `ssoproxy` | 僅限 F5 SNAT IP 存取 |
| F5 Self-IP / SNAT Pool | App Node 1..N | TCP `8081` | 轉發至 `captchaservice` | 僅限 F5 SNAT IP 存取 |
| 內網管理主機（固定 IP） | App Node 1..N | TCP `8080` | 呼叫 `/api/Mgr/*` 熱更新與查詢 | 須同時列於 OS 防火牆與 `BypassIP` |
| App Node 1..N | Redis Node 1..3 | TCP `6379`, `26379` | Redis 讀寫與 Sentinel 拓樸探索 | 僅限 App Node 與 Redis 節點互連 |
| Redis Node 1..3 | Redis Node 1..3 | TCP `6379`, `26379` | 主從複製與 Sentinel 心跳投票 | 三節點雙向互通 |
| App Node 1..N | 企業 MSSQL Server | TCP `1433`（或自訂埠） | 啟動載入與發佈 YARP 路由組態 | `captchaservice` **不需**連 MSSQL |
| App Node 1..N | 後端業務系統（Target Web） | 依各系統埠號（HTTP/HTTPS） | YARP 反向代理轉發 | 依實際路由表開放 |

---

## 3. 三種部署方案深度比較矩陣

考量貴單位為 **Air-gapped 離線環境**、服務皆為 **.NET 10.0** 且需**自建 3 節點 Redis Sentinel HA**，以下針對三種候選方案進行全面比較：

| 評估維度 | 方案 A：Linux VM + Docker Compose（離線映像檔） | 方案 B1：Linux VM 原生 .NET 10 + `systemd` | 方案 B2：Windows Server + IIS（ANCM） |
| :--- | :--- | :--- | :--- |
| **綜合推薦度** | ⭐⭐⭐⭐⭐ **最推薦（首選）** | ⭐⭐⭐⭐ **次推薦（無容器環境首選）** | ⭐⭐⭐ **僅在團隊限用 Windows/IIS 時採用** |
| **Air-gapped 離線搬運與依賴管理** | **極佳**：於建置機編譯完成後打包單一版本化 `.tar.gz` 映像檔（含 `.NET 10` Runtime、ICU 語系與時區），正式機只需裝一次 Docker Engine，**零 OS 套件漂移**。 | **中等**：需於正式機離線安裝 `.NET 10 ASP.NET Core Runtime` + `icu-libs`/`tzdata`（或發佈為 `--self-contained` 單體封包，體積較大但免裝 Runtime）。 | **中等偏繁瑣**：正式機必須離線安裝 **ASP.NET Core 10.0 Hosting Bundle（含 IIS ANCM v2）**，每次 .NET 安全修補皆需逐台重裝 Hosting Bundle 並重啟 IIS。 |
| **跨環境一致性（與開發/PoC 落差）** | **最高**：與現有 `ssoproxy/dockerfile`、`captchaservice/dockerfile` 幾乎 100% 一致，不易出現環境差異 bug。 | **高**：與 Linux 容器底層一致（同樣使用 Kestrel、相同檔案系統路徑慣例與 `TZ=Asia/Taipei`）。 | **較低（隱藏陷阱多）**：NLog 預設 `/app/logs` 路徑、IIS `Server`/`X-Powered-By` 標頭殘留、AppPool Idle Timeout 冷啟動、`web.config` 權限與環境變數格式皆與現有專案不同，需額外測試驗證。 |
| **更新與回滾速度（RTO）** | **秒級（< 30 秒）**：`docker load` 新版後改 `.env` 版號執行 `docker compose up -d`；回滾僅改回舊版 Tag 即刻恢復。 | **秒級（< 15 秒）**：搭配 `/opt/ssoproxy/releases/<ver>` + `current` 軟連結（symlink）切換並 `systemctl restart`。 | **分鐘級（1~3 分鐘）**：需停用 AppPool（避免 DLL 檔案鎖定）、替換檔案或切換 IIS 實體路徑再重啟。 |
| **安全性與行程隔離** | **最佳**：容器層檔案系統隔離、`USER $APP_UID` 非 root、可設 `read_only: true`、`no-new-privileges`、CPU/RAM 硬上限（`mem_limit`）。 | **良好**：透過 `systemd` `User=ssoproxy` + `ProtectSystem=strict` + `MemoryMax` 達到高強度沙箱隔離。 | **中等**：透過獨立 AppPool Identity / gMSA 隔離，但與 Windows 系統服務共用主機核心與檔案系統，設定疏漏風險較高。 |
| **自建 3 節點 Redis Sentinel 相容性** | **原生一致**：可用同一套離線 `redis:7.2-alpine` 映像檔 + Compose 部署，維運體驗完全統一。 | **原生一致**：直接透過 Linux 離線 RPM/DEB 安裝原生 `redis-server` / `redis-sentinel`（`systemd` 管理），效能略優於容器層。 | **架構割裂**：Redis 官方**不支援原生 Windows Server**，採用方案 B2 時仍必須另開 **3 台 Linux VM** 專責部署 Redis Sentinel，造成雙作業系統維運負擔。 |
| **內建基礎知識門檻** | 需維運人員熟悉 Docker Engine / Docker Compose 基本操作與離線 `docker load`。 | 需維運人員熟悉 Linux `systemd`、`journalctl`、`logrotate` 與 symlink 發佈。 | Windows/IIS 維運團隊最熟悉，具圖形介面（IIS Manager），對既有微軟生態友善。 |
| **效能與資源開銷** | 極低（Linux Namespace 幾乎無 CPU 損耗，Docker Daemon 僅佔極少 RAM）。 | 最低（Bare-metal / VM 直跑 Kestrel，無容器網路層開銷）。 | 中等（IIS + Windows Server OS 本身記憶體基底開銷顯著高於 Linux VM）。 |

### 選型建議結論

1. **若貴單位正式機允許安裝 Docker Engine**：強烈建議採 **方案 A（Linux + Docker Compose 離線部署）**——可最大化重用既有 Dockerfile、徹底消除離線主機套件版本漂移、並用統一方式管理 `ssoproxy`、`captchaservice` 與 3 節點 `Redis Sentinel`。
2. **若貴單位資安規範禁止正式機安裝容器引擎**：建議優先採 **方案 B1（Linux VM + `systemd`）**——可避開 Windows IIS 的跨平台組態陷阱，且與 3 節點 Linux Redis Sentinel 維持單一 OS 維運體系。
3. **若貴單位作業系統標準僅核准 Windows Server**：則採 **方案 B2（Windows Server + IIS）** 託管 `ssoproxy` / `captchaservice`，並搭配 **3 台獨立 Linux VM** 執行 Redis Sentinel。

---

## 4. 共同基礎元件規劃（適用所有方案）

### 4.1 F5 BIG-IP LTM 配置規格

F5 作為本系統的外部邊界防線，除負載平衡外，還承擔 **TLS 終止、惡意路徑阻斷、第一層驗證碼限流、Cookie Persistence** 四大職責。

#### A. Virtual Server 與 TLS 設定
- **External HTTPS Virtual Server (`:443`)**：
  - 掛載正式網域萬用或 SAN 憑證（涵蓋所有對外子網域，如 `*.company.com`）。
  - 僅啟用 **TLS 1.2 / TLS 1.3**，停用弱加密套件。
  - HTTP Virtual Server (`:80`) 設定 301 Permanent Redirect 至 `https://[HTTP::host][HTTP::uri]`。
  - **關鍵 Header 處理（防偽造 XFF，對應 OWASP A01）**：
    - 在 HTTP Profile 或 iRule 中，**先移除用戶端自帶的 `X-Forwarded-For`、`X-Real-IP`、`X-Forwarded-Proto`、`X-User-Info`**，再由 F5 重新寫入真實來源 IP 與協定：
      - `X-Forwarded-For: [IP::client_addr]`
      - `X-Real-IP: [IP::client_addr]`
      - `X-Forwarded-Proto: https`

#### B. 路徑封鎖與分流規則（Local Traffic Policy / iRule）

| 優先順序 | 路徑條件（不分大小寫正規化後比對） | 動作 | 目的 Pool / 備註 |
| :---: | :--- | :--- | :--- |
| 1 | `/api/Mgr` 或 `/api/Mgr/*` | **Drop / Return 403** | 嚴格禁止外部存取管理端點（僅內網直連主機 `8080`） |
| 2 | `/captcha/internal/*` | **Drop / Return 403** | 嚴格禁止外部存取驗證碼內部核銷端點 |
| 3 | `/captcha/health` 或 `/health` | **Drop / Return 403** | 禁止外部探測健康檢查端點 |
| 4 | 精確比對 `/captcha/api/v1/challenges`（僅允許 `POST`/`OPTIONS`） | **限流 + Path Rewrite → `/api/v1/challenges`** | 導向 `captcha_service_pool`；建議施加第一層 IP 限流（例如 10~30 req/min/IP，超限回 429） |
| 5 | 其他全部路徑 `/*` | **Forward** | 導向 `ssoproxy_pool` |

#### C. Pool 與 Health Monitor 設定

| Pool 名稱 | 成員（Members） | 負載平衡演算法 | Persistence（黏性） | Health Monitor |
| :--- | :--- | :--- | :--- | :--- |
| `ssoproxy_pool` | `AppNode1:8080`, `AppNode2:8080` ... | Least Connections / Round Robin | **Cookie Insert Persistence**（DataProtection 過渡期必開，待改用 Redis Key Ring 後可關閉） | HTTP `GET /health HTTP/1.1\r\nHost: <allowed-host>\r\n\r\n`，預期 `200 OK`（Interval 5s, Timeout 16s） |
| `captcha_service_pool` | `AppNode1:8081`, `AppNode2:8081` ... | Least Connections / Round Robin | 無需（無狀態，驗證碼存於 Redis） | HTTP `GET /health HTTP/1.1\r\nHost: <allowed-host>\r\n\r\n`，預期 `200 OK`（Interval 5s, Timeout 16s） |

> [!WARNING]
> **Health Monitor 的 `Host` 標頭陷阱**：
> 因 `ssoproxy` 與 `captchaservice` 皆啟用了嚴格的 `AllowedHosts` 白名單驗證，F5 的 HTTP Health Monitor 若送出預設無 `Host` 或以 IP 當 `Host` 的探測封包，會收到 `400 Bad Request (Invalid Hostname)` 導致全部節點被 F5 誤判離線！務必在 F5 Monitor 的 Send String 中帶入白名單內的 `Host`（例如 `Host: health.internal.local` 並將其加入 `AllowedHosts`）。

---

### 4.2 自建 3 節點 Redis Sentinel HA 叢集規劃

若僅部署 2 個 Sentinel 且 `quorum = 2`，當任一節點故障時將無法達成多數決而喪失自動故障切換能力。因此本專案 PoC 的 `docker-compose.yml` 與正式環境皆採 **3 節點奇數架構（`quorum = 2`）**。

#### A. 主機佈局選項
- **推薦佈局（獨立 3 台 Redis Linux VM）**：
  - `Redis-1`：Redis Master (`:6379`) + Sentinel 1 (`:26379`)
  - `Redis-2`：Redis Replica (`:6379`) + Sentinel 2 (`:26379`)
  - `Redis-3`：Redis Replica (`:6379`)（或純 Arbiter 僅跑 Sentinel）+ Sentinel 3 (`:26379`)
- **精簡佈局（若硬體受限，2 台 App VM + 1 台獨立輕量 Witness VM）**：
  - `App-1` 兼跑 Redis Master + Sentinel 1、`App-2` 兼跑 Redis Replica + Sentinel 2、`Witness-VM` 跑 Sentinel 3（**切勿把 2 個 Sentinel 放在同一台 VM**，否則該台 VM 掛掉直接失半數）。

#### B. 核心設定規範
- **固定 IP 宣告**：正式環境跨多台 VM 時，於 `redis.conf` 設定 `replica-announce-ip <本機固定IP>`，於 `sentinel.conf` 設定 `sentinel announce-ip <本機固定IP>`，避免 Sentinel 回報 Docker 內部 IP（如 `172.x.x.x`）導致應用節點連不上。
- **Sentinel 法定人數與切換參數**：
  - `sentinel monitor mymaster <REDIS_1_IP> 6379 2`（3 節點、Quorum = 2）
  - `sentinel down-after-milliseconds mymaster 5000`
  - `sentinel failover-timeout mymaster 30000`
  - `sentinel parallel-syncs mymaster 1`
- **認證安全**：
  - Redis：`requirepass <REDIS_PASSWORD>` + `masterauth <REDIS_PASSWORD>`（長度 ≥ 32 字元高強度隨機密碼）。
  - Sentinel：`sentinel auth-pass mymaster <REDIS_PASSWORD>`，並建議同時設定 `sentinel requirepass <SENTINEL_PASSWORD>`（注意：若 Sentinel 本身也設密碼，StackExchange.Redis 連線字串需視版本確認參數相容性；Phase 1 若先維持與現有程式碼 `RedisConnector.cs` 100% 相容，可由 OS 防火牆嚴格限制僅 App Node 與 Redis 節點能存取 `26379`）。
- **持久化與記憶體策略**：
  - 開啟 AOF（`appendonly yes`、`appendfsync everysec`）搭配 RDB 快照，確保意外重啟後線上登入 Token 不遺失。
  - 設定 `maxmemory`（例如主機可用記憶體的 60~70%）並設 `maxmemory-policy noeviction`（配合磁碟與記憶體使用率達 75% 告警），**切勿使用 `allkeys-lru`**，避免 `ssoproxy` 存放的反向代理路由快取或線上 Token 索引鍵被無預警驅逐。
- **StackExchange.Redis 正式連線字串格式**：
  ```text
  <REDIS_1_IP>:26379,<REDIS_2_IP>:26379,<REDIS_3_IP>:26379,password=<REDIS_PASSWORD>,serviceName=mymaster,abortConnect=false,connectTimeout=5000,syncTimeout=5000
  ```
- **Phase 2 TLS 升級路徑（預留）**：待企業內部 CA 憑證核發後，於 Redis/Sentinel 開啟 `tls-port`、`tls-cert-file`、`tls-key-file`、`tls-ca-cert-file`，於各 App 主機／容器匯入企業 Root CA，並將連線字串加上 `ssl=true`。

---

### 4.3 企業 MSSQL 初始化與最小權限規範

1. **修正既有 DDL 語法錯誤**：
   - [database-config/schema.sql](file:///Users/gauciouss/workspace/ssoproxy/database-config/schema.sql#L337) 第 337 行目前為 `@level0type = N'SC  HEMA'`（多出空白），交付 DBA 建立正式資料表前務必修正為 `N'SCHEMA'`。
   - **切勿於正式環境直接執行 `schema.sql` 尾端的範例 `INSERT`（`test1.gd.com` / `test2.gd.com`）**，應另行準備正式路由資料表腳本。
2. **最小權限資料庫帳號（取代 PoC `init-sso.sql` 的 `db_owner`）**：
   - PoC 的 [init-sso.sql](file:///Users/gauciouss/workspace/ssoproxy/database-config/init-sso.sql) 使用了 `CHECK_POLICY = OFF` 並賦予 `db_owner`，正式環境禁止沿用。
   - 正式環境應由 DBA 建置獨立應用帳號（如 `svc_ssoproxy_prod`），符合企業密碼複雜度政策，並僅授與必要資料表權限：
     - `dbo.proxy_cluster`、`dbo.proxy_destination`、`dbo.proxy_route`：`SELECT`（因保留內網 `/api/Mgr/publish` 熱發布，故另需 `INSERT`、`UPDATE`、`DELETE`；若僅由 DBA 異動 DB 則僅給 `SELECT`）。
     - 不給予 `db_owner`、不給予 `DDL` 權限。
3. **連線字串（Phase 1 與 Phase 2 升級路徑）**：
   - **Phase 1（現階段）**：
     ```text
     Server=<SQLSERVER_ADDR>;Database=<MSSQL_DB>;User Id=<MSSQL_APP_USER>;Password=<MSSQL_PASSWORD>;Encrypt=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Connection Timeout=15;
     ```
   - **Phase 2（補齊企業受信任憑證後）**：將企業 Root CA 匯入容器／主機信任存放區，將 `TrustServerCertificate=True` 改為 `TrustServerCertificate=False`。

---

### 4.4 正式環境關鍵組態對照表

> [!CAUTION]
> **程式碼實測發現的重要組態陷阱**：
> 1. [ssoproxy.csproj](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/ssoproxy.csproj#L34-L45) 明確設定了 `appsettings.json` 的 `CopyToPublishDirectory = Never`。不論方案 A 或方案 B，**`dotnet publish` 不會產出 `appsettings.json`**，部署腳本務必獨立提供並掛載／複製正式版 `appsettings.json`！
> 2. PoC [docker-compose.yml](file:///Users/gauciouss/workspace/ssoproxy/docker-compose.yml#L61) 第 61 與 116 行寫成 `./ssoproxy/appSettings.json`（大寫 `S`），在 macOS 可運行但**在大小寫敏感的 Linux 正式機上會掛載成空目錄導致啟動失敗**！正式版務必全面統一為小寫 `appsettings.json`。

#### A. `ssoproxy` 正式環境核心參數

| 組態鍵（環境變數格式） | 正式環境建議值 | 說明 |
| :--- | :--- | :--- |
| `ASPNETCORE_ENVIRONMENT` | `Production` | 嚴禁設為 `Development` |
| `ASPNETCORE_URLS` | `http://+:8080`（方案 B2 IIS 由 ANCM 控管） | 監聽非特權埠 8080 |
| `SSOPROXY_CONTAINER_NAME` | `sso-prod-node1` / `sso-prod-node2` | 區分各節點日誌檔名 |
| `AllowedHosts` | `app1.company.com;app2.company.com;health.internal.local;<NODE_IP>` | 嚴格白名單，移除 `localhost`、`*.gd.com` 與 `sso-poc-*` |
| `SsoCookieDomain` | `.company.com` | 多子網域共用登入態 |
| `Security__RequireSecureCookie` | `true` | 強制 Cookie `Secure` 旗標 |
| `Security__EnableHttpsEnforcement` | `true` | 啟用 HSTS 與 HTTPS 強制重導向（依賴 F5 `X-Forwarded-Proto: https`） |
| `Security__UseHostPrefixCookie` | `false` | 因啟用跨子網域 `SsoCookieDomain`，依規範必須為 `false` |
| `Security__TrustedProxies__0`（`__1`...） | `<F5_SNAT_IP_1>`, `<F5_SNAT_IP_2>` | **必填**！僅填寫 F5 SNAT / Self-IP，確保 `UseForwardedHeaders` 生效 |
| `Jwe__Secret` | `base64:<>=32 bytes 隨機密鑰>` | 使用 `openssl rand -base64 32` 產生，所有節點必須完全一致 |
| `Jwe__KeyId` | `v1` | 金鑰輪替識別碼 |
| `Jwe__TokenExpiryMinutes` | `30`（或依業務需求如 `480`） | Token 存活時間 |
| `DataProtection__KeyDirectory` | `/app/dp-keys`（方案 A）/ 固定資料夾（方案 B） | 須於各節點同步相同初始金鑰檔案 |
| `DataProtection__CertificatePath` | `/app/certs/dp-key.pfx`（或 Windows 實體路徑） | 建議啟用 X.509 憑證加密靜態 DataProtection XML 金鑰 |
| `DataProtection__CertificatePassword` | `<DP_CERT_PASSWORD>` | 存於受控 `.env` / 保險庫 |
| `BypassIP` | `<ADMIN_HOST_IP>`（多個以逗號分隔） | 僅列內網管理主機固定 IP，供 `/api/Mgr/*` 熱更新使用 |
| `CaptchaService__PublicGeneratePath` | `/captcha/api/v1/challenges` | 對應 F5 對外公開路徑 |
| `CaptchaService__InternalBaseUrl` | `http://captchaservice:8080`（方案 A）或 `http://127.0.0.1:8081`（方案 B） | 同機內部呼叫驗證碼核銷端點 |
| `CaptchaService__ApiKey` | `<>=32 字元隨機金鑰>` | 須與 `captchaservice` 端一致 |
| `SsoWhitelist` | 依正式系統精確配置（移除過寬規則） | 建議由 `appsettings.prod.json` 控管 |

#### B. `captchaservice` 正式環境核心參數

| 組態鍵（環境變數格式） | 正式環境建議值 | 說明 |
| :--- | :--- | :--- |
| `ASPNETCORE_ENVIRONMENT` | `Production` | 正式執行環境 |
| `ASPNETCORE_URLS` | `http://+:8080`（方案 A 容器內映射主機 `8081`）；`http://+:8081`（方案 B1） | 與 `ssoproxy` 區隔埠號 |
| `CAPTCHA_CONTAINER_NAME` | `captcha-prod-node1` / `captcha-prod-node2` | 區分各節點日誌檔名 |
| `AllowedHosts` | `app1.company.com;app2.company.com;captchaservice;health.internal.local;127.0.0.1` | 同時允許外部對外網域（經 F5）與內部同機呼叫 Host |
| `CaptchaService__TrustedProxies__0`（`__1`...） | `<F5_SNAT_IP_1>`, `<F5_SNAT_IP_2>` | **必填**！否則 `RateLimitService` 看到的用戶端 IP 全都是 F5 IP，會造成全站誤觸 IP 限流 |
| `CaptchaService__Apps__0__ApiKey` | `<與 ssoproxy 一致的 API Key>` | 保護 `/internal/v1/challenges/verify` |
| `CaptchaService__Apps__0__AllowedOrigins__0`... | `https://app1.company.com`, `https://app2.company.com` | 僅允許正式環境 HTTPS 來源，移除所有 `http://test*.gd.com` 與 `http://localhost` |
| `ConnectionStrings__Redis` | 同 `ssoproxy` 的 3 節點 Sentinel 字串 | 共用 Redis Sentinel HA |

#### C. 正式環境日誌配置（`nlog.prod.config`）
- 將 `internalLogLevel` 由 `Trace` 改為 `Warn`，`internalLogToConsole` 改為 `false`。
- **移除 `plainFile` Target**（減少磁碟雙倍 I/O 並避免純文字日誌遭到 CRLF Log Injection）。
- 將主規則由 `minlevel="Trace"` 調升為 **`minlevel="Info"`**。
- 為 `jsonFile` 加入自動輪替上限，防止磁碟爆滿：
  - `archiveAboveSize="52428800"`（單檔上限 50 MB）
  - `maxArchiveFiles="30"` 或 `maxArchiveDays="30"`（依資安稽核留存天數調整，並可搭配主機 `logrotate` 或 cron 進行 gzip 壓縮歸檔）
- **跨平台路徑提醒**：方案 B2（Windows IIS）不可沿用 `/app/logs/...`，須改為明確磁碟路徑（如 `D:/logs/ssoproxy/...`）。

---

### 4.5 機密管理與金鑰輪替 SOP

1. **機密檔案權限控管**：
   - Linux（方案 A / B1）：集中置於 `/etc/ssoproxy/` 目錄，目錄權限 `750`、檔案權限 `600`，擁有者為 `root`（或專屬部署帳號），**嚴禁放置於 Git 專案目錄內**。
   - Windows（方案 B2）：使用 NTFS ACL 停用權限繼承，僅允許 `SYSTEM`、`Administrators` 與對應 IIS AppPool Identity 具唯讀權限。
2. **DataProtection 初始金鑰同步與憑證加密流程（過渡期）**：
   - 先於單一主機（或安全離線環境）透過企業 PKI 產生一把專門用於加密 DataProtection 金鑰環的 X.509 憑證（`dp-key.pfx`，有效期 2~3 年）。
   - 於 `Node 1` 啟動 `ssoproxy` 產生第一組受 `.pfx` 加密的 `key-*.xml`，再將同一份 `dp-key.pfx` 與 `key-*.xml` 安全複製至 `Node 2..N` 的 `dp-keys` 目錄（權限僅服務帳號可讀寫）。
   - 配合 F5 `ssoproxy_pool` 開啟 Cookie Persistence，確保跨節點與節點重啟期間 Anti-CSRF 驗證穩定。
3. **定期輪替建議週期**：
   - `MSSQL_PASSWORD`、`REDIS_PASSWORD`、`CAPTCHA_SSOPROXY_API_KEY`：每 90~180 天依企業規範輪替。
   - `JWE_SECRET`：每 180~365 天輪替（注意：目前程式碼為單一作用中 `Jwe:Secret` 驗證，輪替後既有線上 Token 將失效需重新登入，建議排定於維護時段執行）。

---

## 5. 方案 A 詳細規劃：Linux VM + Docker Engine + Docker Compose（Air-gapped）

### 5.1 目標主機目錄佈局（每台 App Node 一致）

```text
/opt/ssoproxy/
├── docker-compose.prod.yml          # 正式版 Compose（無 build:，固定版號 Image）
├── config/
│   ├── ssoproxy/
│   │   ├── appsettings.json         # 正式環境組態（唯讀掛載 :ro，小寫檔名）
│   │   └── nlog.config              # 正式版 NLog（Info 等級 + 自動輪替，:ro）
│   └── captchaservice/
│       ├── appsettings.json         # 正式環境組態（:ro）
│       └── nlog.config              # 正式版 NLog（:ro）
└── scripts/
    ├── load-images.sh               # 離線驗章與 docker load 腳本
    └── rolling-upgrade.sh           # 單節點升級與健康檢查腳本

/etc/ssoproxy/                       # 機密專屬目錄（chmod 750）
├── prod.env                         # 機密環境變數（chmod 600，不進 Git）
└── certs/
    └── dp-key.pfx                   # DataProtection 靜態加密憑證（chmod 600）

/var/lib/ssoproxy/dp-keys/           # DataProtection 金鑰目錄（UID 1654 / $APP_UID 擁有）
/var/log/ssoproxy/                   # ssoproxy JSON 日誌（UID 1654 擁有）
/var/log/captchaservice/             # captchaservice JSON 日誌（UID 1654 擁有）
```

> [!NOTE]
> **Alpine `.NET 10` 非 root 使用者權限對應**：
> 現有 Dockerfile 使用 `USER $APP_UID`（`.NET 8/9/10` 官方容器預設 `APP_UID = 1654`）。在 Linux 主機掛載 bind mount 目錄（`/var/log/ssoproxy`、`/var/log/captchaservice`、`/var/lib/ssoproxy/dp-keys`）前，必須先在主機執行 `chown -R 1654:1654 <目錄>`，否則容器啟動時會因無寫入權限而報錯！

### 5.2 容器硬化重點（與 PoC `docker-compose.yml` 的關鍵差異）

| 項目 | PoC `docker-compose.yml` | 正式版 `docker-compose.prod.yml` |
| :--- | :--- | :--- |
| 映像檔來源 | `build:` 即時建置 | 固定語意版號映像檔（如 `ssoproxy:1.0.0`、`captchaservice:1.0.0`） |
| Port 綁定 | 無對外（僅靠同機 Nginx） | `ssoproxy` 綁定 `8080:8080`、`captchaservice` 綁定 `8081:8080`（搭配 OS 防火牆限 F5 / 管理主機） |
| 掛載檔名與權限 | `./ssoproxy/appSettings.json`（大小寫誤且可寫） | `./config/ssoproxy/appsettings.json:/app/appsettings.json:ro`（且不再掛載 `./ssoproxy/Views`） |
| 容器安全強化 | 未設定 | `security_opt: ["no-new-privileges:true"]`、`cap_drop: ["ALL"]`、`read_only: true` + `tmpfs: ["/tmp"]` |
| 資源上限 | 無限制 | 明確設定 `mem_limit`、`cpus`、`pids_limit`，避免單一異常耗盡整台 VM |
| Docker stdout 日誌 | 預設無上限 | `logging: driver: json-file`, `max-size: "50m"`, `max-file: "5"` |
| 重啟與優雅停機 | `restart: always` | `restart: unless-stopped`、`stop_grace_period: 30s`（配合 F5 Drain 讓進行中請求完成） |
| 健康檢查 | `wget --spider http://127.0.0.1:8080/health` | 維持本機 healthcheck（並帶上合法 `Host` 標頭，避免受 `AllowedHosts` 影響） |

### 5.3 Air-gapped 離線建置、打包與搬運流程

```mermaid
flowchart LR
    Build["有網建置機 / CI<br/>docker buildx build<br/>--platform linux/amd64"]
    Save["匯出離線包<br/>docker save | gzip<br/>+ sha256sum 產生校驗檔"]
    Transfer["企業安全傳輸通道<br/>(堡壘機 / 掃毒媒體 / 離線派送)"]
    Verify["正式主機驗章<br/>sha256sum -c<br/>docker load -i"]
    Deploy["滾動更新<br/>F5 Drain → compose up -d<br/>→ Smoke Test → F5 Enable"]

    Build --> Save --> Transfer --> Verify --> Deploy
```

1. **跨架構建置防呆（重要）**：若建置機為 Apple Silicon（arm64）而正式 Linux VM 為 x86_64，必須強制指定 `--platform linux/amd64` 建置並打包 `ssoproxy:<ver>`、`captchaservice:<ver>` 與 `redis:7.2-alpine`。
2. **離線檔案清單**：每次發佈產出單一版本封包 `ssoproxy-release-<ver>.tar.gz` + `SHA256SUMS`，內含：
   - `ssoproxy-<ver>.tar.gz`、`captchaservice-<ver>.tar.gz`（首次另附 `redis-7.2-alpine.tar.gz`）
   - `docker-compose.prod.yml`、`nlog.prod.config`、設定檔差異說明（不包含任何真實機密 `.env`）。
3. **零停機滾動更新 SOP（逐台執行）**：
   1. 於 F5 將 `App Node 1` 在 `ssoproxy_pool` 與 `captcha_service_pool` 設為 **Forced Offline / Disabled（Drain 進行中連線 30 秒）**。
   2. 在 `App Node 1` 驗證 SHA-256 並執行 `docker load` 匯入新版映像檔。
   3. 更新 `/etc/ssoproxy/prod.env` 中的 `APP_VERSION=<new-ver>`，執行 `docker compose --env-file /etc/ssoproxy/prod.env -f /opt/ssoproxy/docker-compose.prod.yml up -d`。
   4. 本機執行健康檢查與本機驗證（`curl -H "Host: <allowed-host>" http://127.0.0.1:8080/health` 與 `:8081/health`），檢視 JSON 日誌確認 YARP 路由載入與 Redis Sentinel 連線成功。
   5. 於 F5 重新啟用 `App Node 1` 並觀察流量與錯誤率 5 分鐘。
   6. 重複步驟 1~5 更新 `App Node 2..N`。
   7. **快速回滾**：若任一節點驗證異常，將 `APP_VERSION` 改回舊版號並重跑 `docker compose up -d` 即可於 30 秒內復原。

### 5.4 自建 3 節點 Redis Sentinel（Docker Compose 離線版）

每台 Redis Linux VM 佈局 `/opt/redis-ha/`，以 `network_mode: host` 執行 `redis` 與 `sentinel` 容器（**強烈建議在多台 VM 跨機 Redis Sentinel 情境使用 `network_mode: host`**，可完全避免 Docker NAT 與 `announce-ip` 埠號轉譯問題）：
- `redis-1`：`redis-server /etc/redis/redis.conf`（Master）+ `redis-sentinel /data/sentinel.conf`
- `redis-2`：`redis-server /etc/redis/redis.conf`（`replicaof <REDIS_1_IP> 6379`）+ `redis-sentinel /data/sentinel.conf`
- `redis-3`：`redis-sentinel /data/sentinel.conf`（及選擇性第二台 Replica）
- 注意：Sentinel 會在執行期間動態改寫 `sentinel.conf`（寫入目前 Master 與 Epoch），因此正式掛載**必須可寫且持久化於主機磁碟**（例如 `/var/lib/redis-sentinel/sentinel.conf`），不可像 PoC 一樣每次重啟都被初始範本覆蓋！

---

## 6. 方案 B 詳細規劃：地端 VM 原生 .NET 10 Binary 部署（不容器化）

### 6.1 方案 B1：Linux VM + `systemd`

#### A. 離線編譯與 Runtime 策略比較
- **做法 1（推薦）：Framework-Dependent + 離線安裝 `.NET 10 ASP.NET Core Runtime`**
  - 建置機執行 `dotnet publish -c Release -o ./publish/ssoproxy`（體積小，約 20~40 MB）。
  - 正式 Linux VM 透過離線 RPM/DEB 或微軟官方 `dotnet-install` tarball 安裝 `aspnetcore-runtime-10.0`（及 `libicu`、`tzdata`）。
  - 優點：OS 層統一修補 .NET 安全更新，不必每次安全修補都重新編譯所有服務。
- **做法 2：Self-Contained（零 Runtime 相依）**
  - 建置機執行 `dotnet publish -c Release -r linux-x64 --self-contained true /p:PublishSingleFile=false -o ./publish/ssoproxy`。
  - 優點：正式機完全不需安裝 `.NET Runtime`（僅需 `libicu` 與 `tzdata`）；缺點：封包較大（每服務約 90~120 MB）且 .NET 修補須重新發佈。

#### B. 目錄結構與 Symlink 原子回滾設計

```text
/opt/ssoproxy/
├── releases/
│   ├── 1.0.0/
│   └── 1.0.1/
├── current -> /opt/ssoproxy/releases/1.0.1    # 切換 symlink 即可秒級升級／回滾
└── config/
    ├── appsettings.json                       # 獨立存放（因 .csproj 不輸出）
    └── nlog.config

/opt/captchaservice/
├── releases/
├── current -> /opt/captchaservice/releases/1.0.1
└── config/
    ├── appsettings.json
    └── nlog.config

/etc/ssoproxy/
├── ssoproxy.env                               # chmod 600（root:ssoproxy 640）
├── captchaservice.env                         # chmod 600（root:ssoproxy 640）
└── certs/dp-key.pfx                           # chmod 640

/var/lib/ssoproxy/dp-keys/                     # chown ssoproxy:ssoproxy
/var/log/ssoproxy/                             # chown ssoproxy:ssoproxy
/var/log/captchaservice/                       # chown ssoproxy:ssoproxy
```

#### C. `systemd` 服務管理與安全強化重點
- 建立獨立無登入權限系統帳號：`useradd -r -s /sbin/nologin -M ssoproxy`。
- 兩個獨立 Unit：`ssoproxy.service`（監聽 `http://0.0.0.0:8080`）與 `captchaservice.service`（監聽 `http://0.0.0.0:8081`）。
- 關鍵參數：
  - `WorkingDirectory=/opt/ssoproxy/current`（並在發佈腳本將 `/opt/ssoproxy/config/appsettings.json` 與 `nlog.config` 軟連結進 `current/`，確保 .NET 與 NLog 準確載入）
  - `EnvironmentFile=/etc/ssoproxy/ssoproxy.env`
  - `Environment=DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false`、`Environment=TZ=Asia/Taipei`
  - `Restart=always`、`RestartSec=5`、`TimeoutStopSec=30`
  - `LimitNOFILE=65536`（高並發反向代理必調高檔案描述子上限！）
  - 沙箱強化：`NoNewPrivileges=true`、`PrivateTmp=true`、`ProtectSystem=strict`、`ProtectHome=true`、`ReadWritePaths=/var/log/ssoproxy /var/lib/ssoproxy/dp-keys`
- **Redis Sentinel**：於 3 台 Redis Linux VM 透過離線 RPM/DEB 安裝原生 `redis` 套件，啟用 `redis.service` 與 `redis-sentinel.service`（設定 `LimitNOFILE=65536`、關閉 Transparent Huge Pages、`vm.overcommit_memory=1`）。

---

### 6.2 方案 B2：Windows Server + IIS（ASP.NET Core Hosting Bundle）

#### A. 前置安裝與架構限制
1. 每台 Windows App VM 離線安裝 **IIS（含 WebSocket Protocol，供未來後端 Web 應用代理）** 與 **.NET 10.0 Windows Hosting Bundle（含 ASP.NET Core Module v2 / ANCM）**。
2. **重要限制（Redis Sentinel）**：Redis 官方不支援原生 Windows Server；採用方案 B2 時，**3 節點 Redis Sentinel HA 仍須部署於 3 台獨立 Linux VM**（沿用 5.4 節或 6.1 節做法）。

#### B. IIS 站台與 Application Pool 設計

| 站台名稱 | 繫結埠號 | AppPool 名稱 | Hosting Model | 關鍵 AppPool 設定 |
| :--- | :---: | :--- | :--- | :--- |
| `SSOProxySite` | `HTTP :8080` | `SSOProxyPool` | **InProcess**（效能最佳） | `.NET CLR Version = No Managed Code`、`Start Mode = AlwaysRunning`、`Idle Time-out = 0`、`Load User Profile = True`、停用固定 1740 分鐘無預警回收（改為排程維護時段或關閉自動回收） |
| `CaptchaServiceSite` | `HTTP :8081` | `CaptchaServicePool` | **InProcess** | 同上，與 `SSOProxyPool` 獨立隔離 |

#### C. Windows Server / IIS 專屬陷阱與必做硬化（與 Linux 差異）

1. **移除 IIS 伺服器指紋標頭（OWASP A05）**：
   - `Program.cs` 的 `options.AddServerHeader = false` 僅對 Kestrel 有效，**在 IIS InProcess 模式下 IIS 本身仍會注入 `Server: Microsoft-IIS/10.0` 與 `X-Powered-By: ASP.NET`**。
   - 必須於 `web.config` 設定 `<requestFiltering removeServerHeader="true" />` 並於 `<customHeaders>` 中 `<remove name="X-Powered-By" />`。
2. **修正 NLog 硬編碼 Linux 路徑**：
   - 現有 `ssoproxy/nlog.config` 與 `captchaservice/nlog.config` 寫死 `fileName="/app/logs/..."`，在 Windows 會試圖寫入 `C:\app\logs\`（易因權限不足靜默失敗或污染系統碟）。
   - 正式版 Windows `nlog.config` 必須改為 `D:/logs/ssoproxy/...` 與 `D:/logs/captchaservice/...`，並授與 `IIS AppPool\SSOProxyPool` 與 `IIS AppPool\CaptchaServicePool` 修改權限。
3. **`appsettings.json` 手動佈署**：
   - 同樣受 `ssoproxy.csproj` 的 `CopyToPublishDirectory=Never` 影響，部署腳本須將正式版 `appsettings.json` 複製至站台根目錄（如 `D:\inetpub\ssoproxy\appsettings.json`）。
4. **DataProtection 憑證與金鑰目錄權限**：
   - 設定 `DataProtection:KeyDirectory = D:\ssoproxy\dp-keys`，授與 `IIS AppPool\SSOProxyPool` 讀寫權限。
   - 若使用 `.pfx` 憑證加密，需確認 AppPool 開啟 `Load User Profile = True`（或將憑證匯入本機電腦憑證存放區並授權 AppPool 讀取私鑰），否則 `X509CertificateLoader.LoadPkcs12FromFile` 在 IIS 常見權限錯誤。
5. **機密注入方式**：
   - IIS 不支援 `.env` 檔。建議透過**獨立受 ACL 保護的 `appsettings.Production.json`**（僅 `SYSTEM`、`Administrators`、對應 AppPool 帳號可讀）或 `web.config` 內 `<aspNetCore><environmentVariables>` 注入（同樣嚴格限縮 ACL，且絕不進版控）。
6. **停用自動更新／檔案鎖定部署流程（`app_offline.htm`）**：
   - 配合 F5 Drain 後，於站台放入 `app_offline.htm` 讓 IIS 釋放 DLL 鎖定，再使用 PowerShell 腳本以版本化資料夾切換 IIS Physical Path（可達近秒級回滾），最後移除 `app_offline.htm` 並觸發預熱請求 `/health`。

---

## 7. 上線前必解程式碼阻斷清單（Pre-Go-Live Code Blockers）

> [!CAUTION]
> 依據本專案現況與 [owasp_top10_audit.md](file:///Users/gauciouss/workspace/ssoproxy/owasp_top10_audit.md) 實地程式碼檢核，以下 **P0 項目**為正式環境上線前的**絕對阻斷條件（Release Gates）**——即使基礎設施與 F5 全部配置完成，若未修復 P0 項目，**嚴禁開通真實使用者流量**。

### P0：上線前絕對阻斷項（Must Fix Before Go-Live）

| 編號 | 風險類別 | 程式碼位置 | 問題說明與正式環境衝擊 | 建議修復方向 |
| :---: | :--- | :--- | :--- | :--- |
| **P0-1** | **A04 / A07** 認證與身分模擬 | [LoginService.cs](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Services/Auth/LoginService.cs#L26-L68) | 仍使用硬編碼帳密（`Y789000130`/`0000`、`admin`/`admin123`），且不論誰登入皆寫入固定模擬使用者 JSON（`ID = "Y789000130"`）至 `X-User-Info`。 | 串接正式企業身分驗證來源（IdP / 帳號驗證 API / AD），移除硬編碼測試帳密，並動態回傳該登入者的真實帳號資料。 |
| **P0-2** | **A09** 敏感資訊寫入 Info 日誌 | [LoginService.cs](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Services/Auth/LoginService.cs#L79)、[GlobalDefenseMiddleware.cs](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Middleware/GlobalDefenseMiddleware.cs) | **即使將 `nlog.prod.config` 調升為 `Info`**，`LoginService.cs` 第 79 行仍在 `_logger.Info(...)` **明文記錄完整活體 JWE `{Token}`**！另需同步清查 Middleware / Controller 是否記錄密碼或完整 `Authorization` 標頭。 | 日誌全面禁止輸出完整 Token、密碼、驗證碼答案與 `Authorization` 標頭；僅記錄不可逆 `TokenId`（或遮罩前/後 4 碼）與去敏帳號識別。 |
| **P0-3** | **A01** 權限控制與 IP 信任鏈 | [HttpUtil.cs](file:///Users/gauciouss/workspace/ssoproxy/gd/Util/HttpUtil.cs#L17-L40)、[GlobalDefenseMiddleware.cs](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Middleware/GlobalDefenseMiddleware.cs#L61-L77)、[PathValidatorService.cs](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Services/PathValidatorService.cs) | ① `HttpUtil.GetClientIp()` 未檢查是否來自 `TrustedProxies` 即信賴 `X-Forwarded-For`；② `GlobalDefenseMiddleware` 以 `IndexOf` 做子字串比對 `BypassIP`（可能誤放行其他 IP）；③ 繞過驗證路徑（`IsBypassable`/`BypassIP`）**未先移除用戶端帶入的 `X-User-Info`**，允許偽造身分標頭直達後端；④ 路徑白名單缺少 `..`/`%2e` 正規化且 `^/*/health$` 正則寫法錯誤。 | ① 改以 ASP.NET Core `UseForwardedHeaders()` 解析後的 `HttpContext.Connection.RemoteIpAddress` 為唯一真實 IP 來源；② 入口第一時間無條件 `Headers.Remove("X-User-Info")`；③ 改為精確 IP/CIDR 比對；④ 修補路徑正規化與白名單正則。 |
| **P0-4** | **A08 / 離線環境** 外部 CDN 相依 | [SsoLogin.cshtml](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Views/Home/SsoLogin.cshtml#L82)、[appsettings.json](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/appsettings.json#L36) | 登入頁直接引用外部 `https://cdn.jsdelivr.net/npm/bootstrap-icons@1.11.3/...`（無 SRI 完整性校驗，且內網／封閉環境用戶會發生載入逾時或圖示破圖）。 | 將 `bootstrap-icons` CSS 與字型檔下載自託管於 `ssoproxy/wwwroot/lib/bootstrap-icons/`，並從 CSP 移除 `https://cdn.jsdelivr.net`。 |
| **P0-5** | **DB 初始化** DDL 語法錯誤 | [schema.sql](file:///Users/gauciouss/workspace/ssoproxy/database-config/schema.sql#L337) | 第 337 行 `@level0type = N'SC  HEMA'` 存在多餘空白，直接執行將報錯中斷。 | 修正為 `N'SCHEMA'`，並將正式環境 DDL 與範例 `INSERT` 資料分離。 |

### P1：高風險強化項（建議上線前或 Phase 1.5 儘速完成）

| 編號 | 風險類別 | 程式碼位置 | 問題說明 | 建議修復方向 |
| :---: | :--- | :--- | :--- | :--- |
| **P1-1** | **A01 / A10** 管理 API 驗證與 SSRF | [MgrController.cs](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Controllers/MgrController.cs#L15-L135) | `MgrController` 僅依賴來源 IP 白名單，缺乏強認證；`/api/Mgr/publish` 未驗證 `destination.Address` 網段/協定（SSRF 風險），且多表寫入未使用 DB Transaction。 | 加入獨立服務間認證（API Key / HMAC / mTLS）、對 `destination.Address` 套用允許目標清單驗證，並包入單一 DB Transaction。 |
| **P1-2** | **A04 / A07** 暴力破解防護 | [HomeController.cs](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Controllers/HomeController.cs)、[AuthController.cs](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Controllers/AuthController.cs) | `/Login/SubmitSsoLogin` 與 `/api/Auth/token` 缺乏 Rate Limiting 與連續登入失敗鎖定機制（尤其 `/api/Auth/token` 無圖形驗證碼）。 | 啟用 ASP.NET Core `AddRateLimiter` 並於 Redis 實作帳號/IP 失敗次數退避與暫時鎖定。 |
| **P1-3** | **A03** Regex Timeout 與注入防護 | [SqlInjectionGuard.cs](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Repository/SqlInjectionGuard.cs)、[SecurityFilterMiddleware.cs](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Middleware/SecurityFilterMiddleware.cs) | 黑名單 Regex 缺 `matchTimeout`（ReDoS 風險）、未檢查 JSON Body、純文字日誌未過濾 `\r\n`（Log Injection）。 | 所有 Regex 加入 `100ms` timeout；於日誌層過濾換行控制字元。 |
| **P1-4** | **可觀測性** 健康檢查深化 | [ssoproxy/Program.cs](file:///Users/gauciouss/workspace/ssoproxy/ssoproxy/Program.cs#L167)、[captchaservice/Program.cs](file:///Users/gauciouss/workspace/ssoproxy/captchaservice/Program.cs#L114) | 目前 `/health` 僅回傳固定 200 OK，若節點與 Redis 或 MSSQL 斷線，F5 仍會持續將流量導入故障節點。 | 區分 `/health/live`（存活）與 `/health/ready`（實測 Redis `PING` 與 YARP 路由已載入），供 F5 精準剔除異常節點。 |

### P2：中長期架構演進項（Phase 2）

1. **DataProtection 改存 Redis**：於 `ssoproxy/Program.cs` 導入 `Microsoft.AspNetCore.DataProtection.StackExchangeRedis`，將金鑰環集中加密存放於 Redis Sentinel，即可**移除 F5 Cookie Persistence 與手動金鑰同步**，達成 100% 無狀態水平擴展。
2. **內網全面 TLS 加密（補齊 OWASP A02）**：MSSQL 升級 `TrustServerCertificate=False` + 企業 Root CA；Redis Sentinel 升級 `tls-port` + `ssl=true`。
3. **Redis 反向代理設定快取完整性校驗（OWASP A08）**：對快取於 Redis 的 YARP JSON 快照加入 HMAC-SHA256 簽章驗證。
4. **集中式日誌與告警**：於各主機安裝 Filebeat 收集 `/var/log/ssoproxy/*.log` 與 `/var/log/captchaservice/*.log` 送往 ELK / SIEM，建立 `[SSO_GLOBAL_CRASH]`、`[SSO_AUTH_FAIL]` 異常激增與 Redis 記憶體告警。

---

## 8. 上線前檢核與驗收清單（Go-Live Checklist）

### 8.1 基礎設施與安全驗收
- [ ] **P0 程式碼阻斷項**（P0-1 ~ P0-5）已全數修復並通過單元測試與安全重驗。
- [ ] 3 節點 Redis Sentinel 通過 **主節點斷電／停止服務演練**：確認在 15 秒內自動選出新 Master，`ssoproxy` 與 `captchaservice` 無須重啟即自動恢復服務。
- [ ] F5 外部存取測試：
  - [ ] `GET https://app1.company.com/api/Mgr/config` → 回傳 **403**
  - [ ] `POST https://app1.company.com/captcha/internal/v1/challenges/verify` → 回傳 **403**
  - [ ] `GET https://app1.company.com/captcha/health` 與 `/health` → 回傳 **403**
  - [ ] `HTTP :80` 自動 301 重導至 `HTTPS :443`
- [ ] 內網管理主機白名單測試：
  - [ ] 授權管理主機呼叫 `http://<AppNode>:8080/api/Mgr/config` → **200 OK**
  - [ ] 非授權內網主機呼叫同一端點 → **防火牆阻擋 / 403**
- [ ] 安全回應標頭與 Cookie 檢核：
  - [ ] 登入回應 Cookie 具 `Secure`、`HttpOnly`、`SameSite=Lax`、`Domain=.company.com`
  - [ ] 回應含 `Strict-Transport-Security`、`X-Content-Type-Options: nosniff`、`X-Frame-Options: DENY`，且**不含** `Server`（Kestrel/IIS）與 `X-Powered-By` 標頭。

### 8.2 業務與故障演練驗收
- [ ] 跨子網域 SSO 驗證：於 `https://app1.company.com` 登入（含圖形驗證碼），切換至 `https://app2.company.com` 免重新登入且後端正確收到 `X-User-Info`、未收到 `Authorization`。
- [ ] 圖形驗證碼單次消耗與限流驗證：同一 `captchaId` 重送第 2 次必須失敗；連續超額請求 `/captcha/api/v1/challenges` 觸發 429，且確認限流依據為**真實用戶端 IP**（而非 F5 IP）。
- [ ] 日誌檢核：確認日誌等級為 `Info`、僅產出 JSON 檔、無 `plainFile`、無明文密碼或完整 Token 外洩。
- [ ] 滾動重啟演練：透過 F5 Drain 下線 `Node 1` → 重啟服務 → 恢復上線，全程線上使用者無感且無 5xx 錯誤。

---

## 9. 審閱後下一步（Next Steps）

請團隊審閱本規劃書並確認以下兩點後，我將立即為您產出對應的 `deploy/` 實際檔案、硬化組態範本與自動化腳本：

1. **確認正式採用的部署方案**：
   - 採 **方案 A（Linux + Docker Compose 離線版）**？
   - 或 **方案 B1（Linux + `systemd`）** / **方案 B2（Windows Server + IIS）**？
   - 或需要 **方案 A + 方案 B1/B2 同時產出**？
2. **確認（或先以佔位符產出）環境參數**：正式對外子網域清單、F5 SNAT IP 清單、管理主機 IP、App Node 數量與 Redis 節點 IP 規劃。
