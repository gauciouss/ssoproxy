# 系統設計與 AI 實作藍圖 (System Design & AI Implementation Blueprint): [Project-Name]

> **AI 代理人最高指導原則 (AI Agent Instruction)：** 本文件為本專案架構設計、資料契約、開發規範與可觀測性規則的「單一事實來源（Single Source of Truth, SSOT）」。在生成或修改任何程式碼時，必須嚴格遵守以下定義的 `Controller -> Service -> Repository / Proxy` 生命週期、`gd.Util.Profiler.StartLog` 強制方法追蹤規範、**全面使用 `gd.Core.GDException` 轉拋出例外**、**所有條件與邏輯判斷必須優先確認並採用 `gd.Util` 既有工具方法**、PII 遮罩政策（僅遮罩密碼與信用卡號）、目錄邊界以及 `DO / DON'T` 護欄。

---

## 1. 系統背景與技術棧 (System Context & Tech Stack)

* **系統核心職責：** [簡述系統核心職責，例如：API Gateway 與統一身分驗證閘道服務，負責協調內部資料庫策略與外部認證/下游微服務 API 呼叫。]
* **執行環境與框架：**
  * **後端 (Backend)：** .NET 10 (ASP.NET Core Web API / Controller 架構)
  * **內部共用元件：**
    * `gd.Util`（強制使用 `gd.Util.Profiler` 進行方法效能與 I/O 日誌追蹤；**所有邏輯/狀態/格式判斷必須優先檢索並呼叫 `gd.Util` 內建工具類別方法**）
    * `gd.Core`（強制使用 `gd.Core.GDException` 作為全系統唯一標準例外封裝類別）
  * **前端 / BFF：** Nuxt 3 (Vue 3, TypeScript, Nitro Server)
  * **HTTP 彈性容錯：** `Microsoft.Extensions.Http.Resilience` (Polly 重試 / 逾時 / 熔斷機制)
* **資料庫與快取：**
  * **主要資料庫：** Microsoft SQL Server 2022 (EF Core / Dapper)
  * **分散式快取與 Session：** Redis Sentinel (Master-Slave 架構)
* **基礎設施與可觀測性：**
  * **部署方式：** Docker / Podman（支援離線/氣隙環境與私有映像檔倉庫 Private Registry）
  * **日誌規範：** 透過 `Elastic.CommonSchema.Serilog` (.NET) 與 `@elastic/ecs-pino-format` (Nuxt) 輸出單行 NDJSON -> Grafana Alloy / Filebeat -> Elasticsearch

---

## 2. 目錄結構與模組邊界 (Directory & Module Boundaries)

AI 必須嚴格將新生成的檔案放置於以下指定的目錄中，嚴禁跨層級直接相依。

```text
/
├── design.md                      # [SSOT] 本架構設計與 AI 規範文件
├── src/
│   ├── Backend.Api/               # [表現層 Presentation Layer] 接收 HTTP 請求、參數驗證、呼叫 Service、回傳標準 Envelope
│   │   ├── Controllers/           # API Controllers (*Controller.cs，嚴禁包含商業邏輯或直接呼叫 Repo/Proxy)
│   │   ├── Middlewares/           # 全域例外處理（專責攔截 gd.Core.GDException）、TraceId 注入、ECS 日誌記錄
│   │   ├── Filters/               # Action Filters（如模型驗證、權限檢核）
│   │   └── Program.cs             # DI 註冊、HttpClient 設定與 Serilog ECS 初始化
│   ├── Backend.Core/              # [領域與服務層 Domain & Service Layer] 核心商業邏輯與抽象介面（參考 gd.Core 與 gd.Util）
│   │   ├── Entities/              # 資料庫實體模型（對應 DB Table）
│   │   ├── Models/                # 內部 DTO、API Request/Response 模型、外部 API 契約模型
│   │   ├── Interfaces/            # 抽象介面定義
│   │   │   ├── Repositories/      # 資料庫存取介面 (I*Repository.cs)
│   │   │   └── Proxies/           # 外部 API 存取介面 (I*Proxy.cs)
│   │   └── Services/              # 商業邏輯服務 (*Service.cs，協調 Repository 與 Proxy)
│   └── Backend.Infrastructure/    # [資料存取與整合層 Data Access & Integration Layer] 外部資料源實作
│       ├── Repositories/          # 資料庫存取實作 (*Repository.cs，僅操作 DbContext / SQL / Redis)
│       └── Proxies/               # 外部 API 呼叫實作 (*Proxy.cs，封裝 HttpClient、Header 注入與外部錯誤轉換)
├── frontend/                      # [Nuxt 3 應用程式]
│   ├── server/                    # Nitro BFF 層
│   │   ├── api/                   # Server API 路由（呼叫 Backend API，禁止直接連 DB）
│   │   └── utils/                 # Pino ECS Logger 封裝與通用工具
│   ├── composables/               # 前端可複用狀態與邏輯 (use*.ts)
│   └── components/                # 純 UI 元件（禁止直接呼叫 fetch/useFetch）
└── tests/                         # 單元測試與整合測試 (xUnit / Vitest)
```

### 生命週期與相依性鐵律 (Strict Lifecycle & Dependency Rules)
1. **標準執行流向：** `Controller` -> `Service` -> `Repository`（資料源為 DB / Cache）**或** `Proxy`（資料源為外部 API）。
2. **分層隔離原則：**
   * `Controller` **只能**注入並呼叫 `*Service` 介面或類別。
   * `Service` **只能**透過呼叫 `I*Repository` 與 `I*Proxy` 來編排商業邏輯。
   * `Repository` **只能**與資料庫（MSSQL）或快取（Redis）互動，嚴禁在 Repository 內發起 HTTP 呼叫。
   * `Proxy` **只能**透過 `IHttpClientFactory` 與外部 HTTP/gRPC API 通訊，嚴禁在 Proxy 內存取 `DbContext`。
3. **專案參考方向 (Project Reference)：**
   * `Backend.Api` -> `Backend.Core` 與 `Backend.Infrastructure`（僅供 Program.cs 進行 DI 註冊）
   * `Backend.Infrastructure` -> `Backend.Core`
   * `Backend.Core` -> **僅允許參考基礎共用庫（`gd.Core`、`gd.Util`），零其他專案相依**

---

## 3. 核心資料模型與介面契約 (Core Data Models & Contracts)

### 3.1 API 請求與回應標準封裝 (`gd.Core.RequestEntity` / `gd.Core.ResponseEntity`)
`Controllers/` 下的所有 REST API 端點都必須統一採用 `gd.Core.RequestEntity` 接收請求，並以 `gd.Core.ResponseEntity` 回傳標準封裝結構。無論正常回應或由 Global Exception Middleware 攔截 `gd.Core.GDException` 產生的錯誤回應，皆使用同一 `ResponseEntity` 結構，並透過 `Header.Code`（對應 `gd.Core.GDExCode`）區分執行結果：

```csharp
// 後端標準請求封裝 (gd.Core.RequestEntity)
public class RequestEntity
{
    public RequestHeader Header { get; set; } = new RequestHeader();

    public Object Body { get; set; } = new Object();

    public class RequestHeader
    {
    }
}

// 後端標準回應封裝 (gd.Core.ResponseEntity)
public class ResponseEntity
{
    public Object? Body { get; set; }

    public ResponseHeader Header { get; set; }

    public ResponseEntity()
    {
        Body = null;
        Header = new ResponseHeader(string.Empty, string.Empty, 0);
    }

    public ResponseEntity(Object? body, ResponseHeader header)
    {
        Body = body;
        Header = header;
    }

    public ResponseEntity(Object? body, string code, string message, Double execTime)
    {
        Body = body;
        Header = new ResponseHeader(code, message, execTime);
    }

    public ResponseEntity(Object? body, GDExCode code, Double execTime)
    {
        Body = body;
        Header = new ResponseHeader(code.Code, code.Message, execTime);
    }
}

public class ResponseHeader
{
    public string Code { get; set; } = string.Empty;    // 對應 GDExCode / GDException.ErrorCode（例如："00-000" 成功、"99-999" 未知錯誤）

    public string Message { get; set; } = string.Empty; // 供用戶端顯示的安全、人類可讀訊息（對應 GDExCode.Message）

    public Double ExecTime { get; set; }                // API 執行耗時（毫秒）

    public ResponseHeader(string code, string message, Double execTime)
    {
        Code = code;
        Message = message;
        ExecTime = execTime;
    }
}
```

對應之前端 / BFF TypeScript 契約（JSON 預設採 camelCase 序列化）：

```typescript
export interface RequestHeader {
    [key: string]: unknown;
}

export interface RequestEntity<TBody = Record<string, unknown>> {
    header: RequestHeader;
    body: TBody;
}

export interface ResponseHeader {
    code: string;     // 對應 GDExCode / GDException.ErrorCode（例如："00-000"、"99-001"、"99-999"）
    message: string;  // 供用戶端顯示的安全、人類可讀訊息
    execTime: number; // API 執行耗時（毫秒，對應後端 Double）
}

export interface ResponseEntity<TBody = unknown> {
    body: TBody | null;
    header: ResponseHeader;
}
```

### 3.2 Repository 與 Proxy 介面契約範例

```csharp
// Backend.Core/Interfaces/Repositories/IRoutePolicyRepository.cs（資料源：DB）
public interface IRoutePolicyRepository
{
    Task<RoutePolicy?> GetByPathPrefixAsync(string pathPrefix, CancellationToken ct = default);
}

// Backend.Core/Interfaces/Proxies/IAuthCenterProxy.cs（資料源：外部 API）
public interface IAuthCenterProxy
{
    Task<UserProfileDto> ValidateTokenAsync(string bearerToken, CancellationToken ct = default);
}
```

---

## 4. APGW 執行生命週期 (APGW Execution Lifecycle)

### 4.1 請求處理生命週期 (`Controller -> Service -> Repository / Proxy`)
AI 實作 API Gateway 端點與商業邏輯編排時，必須嚴格遵循以下循序流程：

```mermaid
sequenceDiagram
    autonumber
    actor Client as 用戶端 (Client)
    participant Ctrl as Backend.Api<br/>(Controller)
    participant Svc as Backend.Core<br/>(Service)
    participant Repo as Backend.Infrastructure<br/>(Repository - DB/Cache)
    participant Proxy as Backend.Infrastructure<br/>(Proxy - 外部 API)

    Client->>Ctrl: HTTP 請求 (Bearer Token + Payload)
    Ctrl->>Ctrl: StartLog(傳入參數) -> 使用 gd.Util 檢核輸入 -> 擷取 trace.id
    Ctrl->>Svc: 呼叫商業邏輯方法(dto, ct)
    Svc->>Svc: StartLog(傳入參數) -> 優先呼叫 gd.Util 工具方法進行判斷
    
    rect rgb(240, 248, 255)
        Note over Svc,Repo: 資料源 1：資料庫 / 快取 (DB / Cache)
        Svc->>Repo: 查詢路由策略或本地狀態 (DB/Redis)
        Repo->>Repo: StartLog(傳入參數) -> 查詢 -> LogReturn(傳入參數, 回傳值)
        Repo-->>Svc: 回傳 Domain Entity（若發生例外則記錄後轉拋 gd.Core.GDException）
    end

    rect rgb(255, 245, 238)
        Note over Svc,Proxy: 資料源 2：外部 API (External API)
        Svc->>Proxy: 呼叫外部驗證中心或下游服務 API
        Proxy->>Proxy: StartLog(傳入參數) -> HTTP 呼叫 -> LogReturn(傳入參數, 回傳值)
        Proxy-->>Svc: 回傳外部 API DTO（若發生例外則記錄後轉拋 gd.Core.GDException）
    end

    Svc->>Svc: LogReturn(傳入參數, 結果) [或 Catch: LogError(ex, 傳入參數) -> 轉拋 GDException]
    Svc-->>Ctrl: 回傳結果 DTO（或拋出 gd.Core.GDException）
    Ctrl->>Ctrl: LogReturn(傳入參數, 回應封裝)
    Ctrl-->>Client: 200 OK (ResponseEntity)
```

---

## 5. 開發、可觀測性與 PII 護欄 (Coding, Observability & PII Guardrails)

AI 在撰寫 `Controller`、`Service`、`Repository` 與 `Proxy` 程式碼時，必須嚴格遵守以下硬性規定與開發護欄。

### 5.1 後端開發三大鐵律 (硬性規定 / HARD REQUIREMENTS)

#### 規定 A：三點式方法日誌生命週期 (`gd.Util.Profiler`)
`Controller`、`Service`、`Repository` 與 `Proxy` 中的每一個公開/商業邏輯方法，**必須**嚴格使用 `gd.Util.Profiler` 實作以下記錄：
1. **方法進入點（第一行）：** 方法的第一行可執行程式碼**必須**呼叫 `gd.Util.Profiler.StartLog(...)`，記錄起始時間與所有傳入的參數內容（序列化時排除 `CancellationToken`）。
2. **回傳前（正常路徑）：** 在每一個 `return` 陳述式（包含提早返回 Early Return）的正上方，**必須**同時記錄「原始傳入參數」與「即將回傳的值」。
3. **例外處理（`catch` 區塊）：** 每一個 `try-catch` 區塊，**必須**先記錄「捕獲的例外物件（`ex`）」與「原始傳入參數」。

#### 規定 B：統一使用 `gd.Core.GDException` 轉拋出例外
1. **全系統唯一例外出口：** 任何層級（`Controller`、`Service`、`Repository`、`Proxy`）所有可能發生的例外（包含資料庫連線/SQL 例外、HTTP 通訊/逾時例外、序列化錯誤、商業邏輯驗證失敗），**一律必須轉換並拋出自定義的 `gd.Core.GDException`**。
2. **禁止裸拋系統原生例外：** 嚴禁直接向外拋出未包裝的系統原生例外（如 `Exception`、`SqlException`、`HttpRequestException`、`NullReferenceException`、`ArgumentException` 等）。
3. **避免重複包裝：** 若捕獲到的 `ex` 已經是 `gd.Core.GDException`，在執行完 `profiler.LogError(ex, inputParams)` 記錄後直接 `throw;` 原樣向上傳遞；若為其他非 `GDException` 例外，則必須先記錄後再包裝為 `new gd.Core.GDException(...)`（保留內部例外 `innerException` 與對應錯誤碼）拋出。

#### 規定 C：優先採用 `gd.Util` 工具類別進行所有邏輯判斷
1. **強制先行檢索：** 在撰寫任何資料驗證、空值檢查（Null/Empty Check）、字串格式比對（Email、身分證、手機、URL、JSON 合法性）、集合狀態判斷、日期區間檢核或型別轉換邏輯前，AI **必須先檢查專案參考的 `gd.Util` 命名空間下是否已提供對應的工具類別與 Method**。
2. **嚴禁重複造輪子：** 只要 `gd.Util` 中存在相對應的判斷方法，**一律強制呼叫 `gd.Util` 的方法**，禁止自行手寫正則表達式（Regex）、手動 `string.IsNullOrWhiteSpace` 組合判斷或自建重複的 Helper 函式。僅在確認 `gd.Util` 無對應功能時，方可自行實作並考慮抽離至共用工具。

### 5.2 PII 與敏感資料處理政策 (嚴格範圍界定)
為確保跨服務的完整稽核追蹤能力與快速除錯效率：
* **必須遮罩 (`"[REDACTED]"`)：** **僅限**「密碼」（例如 `password`、`pwd`、`passwd`、`newPassword`、`oldPassword`）與「信用卡號 / CVV」（例如 `creditCard`、`cardNumber`、`cvv`、`cvc`）必須進行完全遮罩。
* **必須完整記錄（禁止遮罩）：** 除上述兩者外，其餘所有資料——包含 **Bearer Token、JWT、API Key、`Authorization` 標頭、身分證字號、手機號碼、Email、姓名，以及完整的 Request/Response DTO**——皆**必須**完整記錄，不得截斷或遮罩。

### 5.3 分層職責與錯誤轉換邊界
* **DO (Controller)：** 保持 Controller 精簡。僅驗證輸入模型、呼叫單一 `Service` 方法，並將回傳的 DTO 包裝為 `gd.Core.ResponseEntity`。遇到例外一律轉拋 `gd.Core.GDException` 交由全域例外中介軟體處理。
* **DON'T (Controller)：** 嚴禁在 Controller 中直接注入 `DbContext`、`I*Repository`、`I*Proxy` 或 `HttpClient`。
* **DO (Service)：** 遇到商業規則違反時，直接拋出 `new gd.Core.GDException(...)`；捕獲底層非 `GDException` 例外時，記錄後轉換為 `gd.Core.GDException` 拋出。
* **DO (Repository / Proxy)：** 在 `Repository`（DB/Redis 操作）與 `Proxy`（外部 HTTP API 呼叫）內部包覆 `try-catch`，捕獲任何基礎設施例外（如 `DbUpdateException`、`HttpRequestException`、`TaskCanceledException`）時，先記錄 `(ex, inputParams)`，再轉拋為帶有明確錯誤碼的 `gd.Core.GDException`（例如 `DB_QUERY_FAILED`、`PROXY_UPSTREAM_TIMEOUT`）。
* **DON'T (Proxy / Repository)：** 嚴禁將原始的 EF Core Entity 或第三方廠商的原始 JSON 結構直接暴露給 `Controller` 回應，必須映射為內部的 `Models/