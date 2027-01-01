# ADR-0001: 短期內不導入 Kubernetes（採 Linux VM + Docker Compose 分階段演進）

> **日期：** `2026-12-31`  
> **狀態：** `已採納 (Accepted)`  
> **關聯文件：** [production-deployment-plan.md](../deployment/production-deployment-plan.md)

---

## 1. 背景與脈絡 (Context)

本專案近期針對是否導入 Kubernetes（K8s）進行完整評估，經盤點業務關鍵度、機房條件、團隊能力與上線時程，確認以下前提條件：

* **業務關鍵度與合規要求：** `ssoproxy` 為涵蓋金融／出入金（如 `etreasury`）等核心業務的統一邊界入口（Tier-1），單次異常容忍度極低（數分鐘內），且須面對嚴格資安稽核與版本修補（CVE / EOL）規範。
* **機房與資源限制：**
  * 正式環境為**完全無外網（Air-gapped）**隔離環境。
  * 前端已有企業 **F5 BIG-IP LTM** 承擔 TLS 終止、健康檢查、限流與負載平衡。
  * 短期（3~6 個月）僅能申請基本數量 VM（約 **5~6 台一般 Linux VM**，含應用與 Redis）。
  * 目前機房無現成企業 K8s 平台、無私有容器倉庫（Harbor），亦無企業級 CSI 共享儲存。
* **團隊現況：** 無專責 Infra / DevOps 團隊，公司短期內亦不會另建共用企業 K8s 平台；本團隊目前對 K8s 僅停留在開發／測試環境（Minikube / k3s / Docker Desktop）經驗。
* **時程與中期擴展需求：**
  * **短期目標（1~3 個月）：** 先求穩健上線，集中解決上線前 P0 安全阻斷項，不因導入 K8s 延後上線時程。
  * **中期規劃（1~2 年）：** 採混合模式——既有舊系統維持原主機並由 YARP 反向代理，未來預計新增 **10+ 個新開發 Web 系統**需要容器化託管。

## 2. 決策內容 (Decision)

**短期內不導入 Kubernetes（NO-GO）**，改採「**Phase 1 穩健落地、Phase 2 有條件演進**」之分階段策略：

### Phase 1：短期上線（1~3 個月）— NO-GO（維持 Docker Compose）
1. 沿用 [production-deployment-plan.md](../deployment/production-deployment-plan.md) 之 **方案 A（Linux VM + Docker Compose 離線部署）** 託管無狀態邊界雙服務（`ssoproxy`、`captchaservice`）。
2. 自建 **3 節點 Redis Sentinel HA** 獨立部署於 3 台 Linux VM；MSSQL 維持既有企業資料庫。
3. 研發資源全力優先修復 `production-deployment-plan.md` 第 7 節所列的 **5 項 P0 安全阻斷項**（硬編碼登入、Info 日誌明文 JWE Token、`X-User-Info` 未剝離、外部 CDN 相依、DDL 語法錯誤）。

### Phase 2：中長期擴張（6~18 個月）— 有條件重啟評估
日後**必須同時滿足以下 4 項 Go 門檻條件**，才重啟遷移至輕量企業 K8s（如 RKE2 / k3s）或進駐公司共用 K8s 平台之評估：

1. **規模達標：** 確定需容器化託管的新開發系統累積達 **5 個以上**（如 `etreasury` 等），Docker Compose 手動維運成本開始高於平台維護成本。
2. **基礎配套與演練就緒：** 機房已備妥 **私有 Registry（Harbor）** 與 **集中日誌平台（ELK / Loki）**，且團隊已完成至少 **3 個月測試環境 K8s 實戰演練**（涵蓋 etcd 備份還原、節點故障演練、Air-gapped 離線升級）。
3. **完成 K8s-Ready 程式碼改造：** 已於 Phase 1 上線後的迭代中，完成本文件第 4 節列出的 4 項解耦改造。
4. **守住有狀態分離原則：** 未來即使遷移至 K8s，叢集內**僅託管無狀態應用層**；3 節點 Redis Sentinel HA 與 MSSQL 維持部署於 K8s 外部。

## 3. 評估過的其他選項 (Alternatives Considered)

* **選項 A：Linux VM + Docker Compose 離線部署（Phase 1 採納）**
  架構單純、可直接重用既有 Dockerfile，搭配 F5 Drain 即可達成零停機滾動更新與 30 秒內回滾，最符合 1~3 個月上線目標與 5~6 台 VM 額度。
* **選項 B：Phase 1 直接自建 K8s 並納管 Redis Sentinel（否決）**
  在無外網、無 Harbor、無 CSI 共享儲存且團隊缺乏正式環境排錯經驗下，自建 K8s 疊加 etcd / CNI / Ingress / 憑證輪替 / 14 個月 EOL 跨版升級等故障面，與 Tier-1 金融入口 SLA 風險嚴重不對等，且會嚴重排擠 P0 安全修補時程。
* **選項 C：分階段演進（Phase 1 Compose → Phase 2 有條件遷移 K8s，採納為長期路線）**
  兼顧短期穩健交付與長期多系統擴展彈性，容器映像檔未來遷移至 K8s 時可沿用。

| 評估維度 | 選項 A：Docker Compose<br>（**Phase 1 採納**） | 選項 B：Phase 1 直接自建 K8s<br>（**否決**） | 選項 C：Compose → K8s<br>（**長期路線**） |
| :--- | :--- | :--- | :--- |
| **1~3 個月穩健上線可行性** | **高**：重用既有 Dockerfile，專注解 P0 安全項 | **極低**：需同時解 P0 + 雲原生改造 + 建叢集 | **高**：Phase 1 先落地，不卡上線時程 |
| **Tier-1 金融 SLA 風險** | **低**：架構單純，排錯路徑直覺 | **高**：疊加 etcd / CNI / CSI 故障面且缺實戰經驗 | **低→可控**：非正式環境演練 3~6 個月再切入 |
| **Air-gapped 離線維運成本** | **低**：單純搬運 `docker save/load` 映像檔 | **極高**：須維護離線 K8s 包、憑證與大版升級 | **中**：待系統數增多、攤提成本後再投入 |
| **VM 額度適配度（5~6 台）** | **剛剛好**：2 App VM + 3 Redis VM | **吃緊**：HA Control Plane + Worker + Harbor 至少需 6~9+ 台 | **漸進擴充**：隨新系統上線分批申請資源 |
| **10+ 新 Web 系統擴展性** | **中期遇瓶頸**：超過 5~6 套後手動維護變繁瑣 | **高**：原生適合多服務統一排程與發佈 | **高**：瓶頸出現前平滑遷移 |
| **Redis Sentinel HA 穩定度** | **高**：3 台 Linux VM 固定 IP，無儲存層額外風險 | **中低**：無企業 CSI 時放 K8s 內增加維運風險 | **高**：Phase 2 上 K8s 後 Redis 仍維持外部 VM |

## 4. 影響與後果 (Consequences)

* **正面影響：**
  * 避免將 Tier-1 金融核心入口當作 K8s 正式環境練兵場，顯著降低上線風險。
  * 守住 1~3 個月穩健上線時程，確保資源集中於 P0 資安阻斷修補。
  * 完整貼合短期 5~6 台 VM 資源與 Air-gapped 離線限制，並保留既有 Dockerfile 投資。
* **負面影響 / 技術債：**
  * 若未來新開發容器化系統超過 5~6 套仍停留在 Docker Compose，手動管理各服務 Compose 設定、埠號與部署腳本的維運成本將明顯上升，屆時須依 Phase 2 門檻條件啟動遷移評估。
  * Phase 1 仍須透過 F5 Cookie Persistence 配合各節點同步 DataProtection 金鑰，並依賴靜態清單呼叫各節點 `/api/Mgr/publish`。
* **後續追蹤事項（Phase 1 上線後之 K8s-Ready 漸進改造清單）：**
  1. **DataProtection 金鑰集中化：** 修改 [ssoproxy/Program.cs](../../ssoproxy/Program.cs)，將 `PersistKeysToFileSystem("/app/dp-keys")` 改為 `PersistKeysToStackExchangeRedis`（改完即可解除 F5 Sticky Session 依賴）。
  2. **YARP 熱發布叢集廣播：** 調整 [ReverseProxyConfigService.cs](../../ssoproxy/Services/Proxy/ReverseProxyConfigService.cs) 與 [MgrController.cs](../../ssoproxy/Controllers/MgrController.cs)，將 `/api/Mgr/publish` 由「單實例記憶體更新」改為 **Redis Pub/Sub 廣播** 或定時輪詢，避免動態節點下路由狀態不一致。
  3. **解除靜態 IP 強耦合：** 調整 [BypassIpFilter.cs](../../ssoproxy/Filters/BypassIpFilter.cs)、[ssoproxy/Program.cs](../../ssoproxy/Program.cs) 與 [captchaservice/Program.cs](../../captchaservice/Program.cs)，改支援 CIDR（`KnownIPNetworks`），並將 `/api/Mgr/*` 管理認證升級為 API Key / mTLS。
  4. **日誌輸出容器化標準：** 未來遷移至 K8s 前，調整 [ssoproxy/nlog.config](../../ssoproxy/nlog.config) 與 [captchaservice/nlog.config](../../captchaservice/nlog.config)，改採純 `stdout` 單行 JSON 輸出並搭配集中日誌收集系統。
  5. **重審提醒：** 每當規劃新增容器化系統且累積接近 **5 個**，或公司基礎設施（Harbor / 集中日誌 / 共用 K8s）就緒時，再重開本 ADR 檢核 Phase 2 門檻。
