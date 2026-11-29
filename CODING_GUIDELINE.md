# 團隊程式開發規範 (Team Coding Guideline)

> **適用範圍：** 本文件為團隊全體工程師與 AI 協作代理人共同遵守的開發實作標準，內容完全對齊 [DESIGN.md](./DESIGN.md)（單一事實來源, SSOT）與共用函式庫 `gd.Core` / `gd.Util` / `gd.Extensions` 設計。所有新開發功能、重構與 Pull Request 審查皆須依本規範執行。

---

## 目錄

1. [核心設計原則與架構邊界](#1-核心設計原則與架構邊界)
2. [程式碼風格、縮排與命名規範](#2-程式碼風格縮排與命名規範)
3. [API 請求與回應契約 (`RequestEntity` / `ResponseEntity`)](#3-api-請求與回應契約-requestentity--responseentity)
4. [後端開發三大鐵律 (.NET)](#4-後端開發三大鐵律-net)
5. [相依性注入 (DI) 與自動註冊規範](#5-相依性注入-di-與自動註冊規範)
6. [可觀測性、ECS 日誌與 PII 遮罩政策](#6-可觀測性ecs-日誌與-pii-遮罩政策)
7. [各分層標準實作範本 (DO / DON'T)](#7-各分層標準實作範本-do--dont)
8. [資料庫、快取與 HTTP 彈性容錯規範](#8-資料庫快取與-http-彈性容錯規範)
9. [前端與 BFF 開發規範 (Nuxt 3 / Vue 3 / TypeScript)](#9-前端與-bff-開發規範-nuxt-3--vue-3--typescript)
10. [單元測試與整合測試規範](#10-單元測試與整合測試規範)
11. [Git 工作流程與 Code Review 檢核清單](#11-git-工作流程與-code-review-檢核清單)

---

## 1. 核心設計原則與架構邊界

### 1.1 標準請求生命週期
所有後端請求處理必須嚴格遵循單向分層流向：

```text
Client -> Controller (Backend.Api) -> Service (Backend.Core) -> Repository (DB/Cache) 或 Proxy (外部 API)
```

### 1.2 目錄與專案邊界

| 專案 / 目錄 | 層級職責 | 允許相依對象 | 禁止事項 |
| :--- | :--- | :--- | :--- |
| `src/Backend.Api/` | 表現層：HTTP 路由、輸入檢核、呼叫 Service、封裝 `ResponseEntity`、全域例外處理 Middleware、DI 註冊 | `Backend.Core`、`Backend.Infrastructure`（僅限 `Program.cs` DI 註冊）、`gd.Core`、`gd.Util`、`gd.Extensions` | 禁止撰寫商業邏輯；禁止直接注入 `DbContext`、`I*Repository`、`I*Proxy` 或 `HttpClient` |
| `src/Backend.Core/` | 領域與服務層：Entities、Models/DTO、抽象介面 (`I*Repository` / `I*Proxy`)、商業邏輯 (`*Service`) | **僅限** `gd.Core`、`gd.Util`（零其他專案相依） | 禁止直接操作資料庫連線、`DbContext`、Redis Client 或發起 HTTP 請求 |
| `src/Backend.Infrastructure/` | 資料存取與外部整合層：`*Repository`（MSSQL / Redis）與 `*Proxy`（外部 HTTP / gRPC API） | `Backend.Core`、`gd.Core`、`gd.Util` | `Repository` 禁止發起 HTTP 呼叫；`Proxy` 禁止存取 `DbContext`；禁止將原始 EF Entity 或第三方原始 JSON 直接暴露給 `Controller` |
| `frontend/server/` | Nitro BFF 層：轉發並整合 Backend API、伺服器端日誌 (`@elastic/ecs-pino-format`) | Backend API | 禁止直接連線資料庫（MSSQL / Redis） |
| `frontend/composables/` | 前端可複用狀態與資料存取邏輯 (`use*.ts`) | Nitro BFF API (`/api/*`) | 禁止在頁面或元件內散落裸呼叫邏輯 |
| `frontend/components/` | 純 UI 展示與互動元件 | Props / Emits / Composables | 禁止直接呼叫 `fetch` 或 `useFetch` |

---

## 2. 程式碼風格、縮排與命名規範

### 2.1 通用格式規範（強制）
* **縮排規則：** 所有語言（C#、TypeScript、Vue、JSON、YAML、SQL 等）縮排**一律使用 4 格空白（4 spaces）**，**嚴禁使用 Tab 字元（`\t`）**。
* **檔案編碼與換行：** 統一使用 `UTF-8`（不含 BOM），檔案結尾保留單一換行。
* **語言與註解：** 專案文件、XML 註解、業務邏輯註解與 PR 說明統一使用**繁體中文**；程式碼識別字、API 路徑、技術專有名詞維持英文。
* **檔案副檔名與一檔一類：** C# 原始檔必須以 `.cs` 結尾，且檔案名稱須與主要型別名稱完全一致（例如 `ResponseEntity.cs` 對應 `public class ResponseEntity`），避免遺漏副檔名導致編譯器略過。
* **命名空間：** C# 優先使用檔案範圍命名空間（File-scoped namespace，如 `namespace Backend.Core.Services;`）。

### 2.2 C# 命名規範

| 項目 | 命名風格 | 範例 |
| :--- | :--- | :--- |
| Namespace / Class / Record / Struct / Enum | `PascalCase` | `RoutePolicyService`, `UserProfileDto` |
| Interface | `I` + `PascalCase` | `IRoutePolicyRepository`, `IAuthCenterProxy` |
| Public Method / Property / Constant | `PascalCase` | `GetByPathPrefixAsync`, `MaxRetryCount` |
| 非同步方法 (Async Method) | 結尾加 `Async` | `ValidateTokenAsync` |
| 私有欄位 (Private Field) | `_camelCase` | `_logger`, `_routePolicyRepository` |
| 區域變數 / 方法參數 | `camelCase` | `request`, `pathPrefix`, `cancellationToken` |
| Controller / Service / Repository / Proxy | 固定後綴 | `*Controller`, `*Service`, `*Repository`, `*Proxy` |
| 自訂錯誤碼類別 | `*ExCode` 繼承或參考 `GDExCode` | `AuthExCode`, `SsoproxyExCode` |

### 2.3 TypeScript / Vue 3 / Nuxt 3 命名規範

| 項目 | 命名風格 | 範例 |
| :--- | :--- | :--- |
| Vue 元件檔案 | `PascalCase.vue`（多字詞） | `UserProfileCard.vue`, `LoginForm.vue` |
| Composable 檔案與函式 | `use` + `PascalCase` / `camelCase` | `composables/useAuthSession.ts` -> `useAuthSession()` |
| Nitro Server API 檔案 | `kebab-case.[method].ts` | `server/api/auth/login.post.ts` |
| Type / Interface / Enum | `PascalCase`（不加 `I` 前綴） | `RequestEntity`, `ResponseEntity`, `ResponseHeader` |
| 變數 / 函式 / 屬性 | `camelCase` | `execTime`, `fetchUserProfile` |
| 常數 | `UPPER_SNAKE_CASE` | `DEFAULT_TIMEOUT_MS` |

---

## 3. API 請求與回應契約 (`RequestEntity` / `ResponseEntity`)

`Controllers/` 下所有 REST API 端點**必須**統一使用 `gd.Core.RequestEntity` 接收請求，並以 `gd.Core.ResponseEntity` 回傳結果。無論正常回應或由 Global Exception Middleware 攔截 `gd.Core.GDException` 產生的錯誤回應，皆採用同一 `ResponseEntity` 封裝結構，透過 `Header.Code`（對應 `gd.Core.GDExCode`）識別執行狀態。

### 3.1 後端契約 (`gd.Core`)

```csharp
namespace gd.Core;

public class RequestEntity
{
    public RequestHeader Header { get; set; } = new RequestHeader();

    public Object Body { get; set; } = new Object();

    public class RequestHeader
    {
    }
}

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
    public string Code { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public Double ExecTime { get; set; }

    public ResponseHeader(string code, string message, Double execTime)
    {
        Code = code;
        Message = message;
        ExecTime = execTime;
    }
}
```

### 3.2 前端 / BFF TypeScript 契約（JSON 預設 camelCase）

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

### 3.3 標準錯誤碼對照 (`gd.Core.GDExCode`)

| 常數名稱 | 代碼 (`Code`) | 預設訊息 (`Message`) | 使用時機 |
| :--- | :--- | :--- | :--- |
| `GDExCode.Success` | `00-000` | 成功 | 請求正常處理完成 |
| `GDExCode.InvalidInput` | `99-001` | 輸入資料不合法 | 參數驗證失敗、缺漏必填欄位 |
| `GDExCode.NotFound` | `99-002` | 找不到資料 | 查無指定資源或紀錄 |
| `GDExCode.Unauthorized` | `99-003` | 未授權的存取 | 缺少憑證、Token 失效或驗證失敗 |
| `GDExCode.Forbidden` | `99-004` | 禁止存取 | 已認證但無對應權限 |
| `GDExCode.InternalServerError` | `99-005` | 伺服器內部錯誤 | 系統內部非預期錯誤 |
| `GDExCode.ServiceUnavailable` | `99-006` | 服務暫時無法使用 | 下游服務或基礎設施不可用 |
| `GDExCode.Timeout` | `99-007` | 請求逾時 | 資料庫或外部 API 逾時 |
| `GDExCode.Conflict` | `99-008` | 資料衝突 | 唯一鍵衝突、狀態不一致 |
| `GDExCode.BadRequest` | `99-009` | 錯誤的請求 | 請求格式或語意錯誤 |
| `GDExCode.NotImplemented` | `99-010` | 尚未實作的功能 | 功能尚未開放 |
| `GDExCode.UnexpectedDataFormat` | `99-011` | 資料格式不符合預期 | JSON 解析失敗或資料結構異常 |
| `GDExCode.UnknownError` | `99-999` | 未知錯誤 | 未預期之兜底錯誤碼 |

> **模組自訂錯誤碼：** 若既有 `GDExCode` 不足以表達業務錯誤，應於各專案定義專屬 `GDExCode` 靜態常數（例如 `01-001`、`02-001` 等模組前綴），禁止在程式碼中散落魔術字串（Magic Strings）。

---

## 4. 後端開發三大鐵律 (.NET)

所有 `Controller`、`Service`、`Repository` 與 `Proxy` 類別**必須**嚴格落實以下三項硬性規範。

### 4.1 鐵律 A：三點式方法日誌生命週期 (`gd.Util.Profiler`)

每一個公開與商業邏輯方法都必須使用 `gd.Util.Profiler` 完成以下三個記錄點：

1. **方法進入點（第一行可執行程式碼）：**
   * 建立 `Profiler` 實例並立即呼叫 `StartLog(...)`，記錄起始時間與**所有傳入參數**（序列化時排除 `CancellationToken`）。
2. **回傳前（正常路徑，含所有 Early Return）：**
   * 在每一個 `return` 陳述式正上方，呼叫 `StopLog(...)` 並**同時記錄「原始傳入參數」與「即將回傳的值」**。
   * 若需要將 `profiler.ExecutionTime` 寫入 `ResponseEntity`，務必先執行 `profiler.Stop()` 或 `profiler.StopLog(...)`，否則 `ExecutionTime` 會為負值或未計算值。
3. **例外處理（每一個 `catch` 區塊）：**
   * 在任何轉拋或回傳動作之前，先透過 `StopLog(...)` 記錄「捕獲的例外物件 `ex`」與「原始傳入參數」。

### 4.2 鐵律 B：統一使用 `gd.Core.GDException` 轉拋出例外

1. **全系統唯一例外出口：** 任何層級（`Controller`、`Service`、`Repository`、`Proxy`）遭遇業務檢核失敗或基礎設施例外（如 `DbUpdateException`、`SqlException`、`HttpRequestException`、`TaskCanceledException`、`JsonException` 等），**一律必須轉換為 `gd.Core.GDException` 拋出**。
2. **嚴禁裸拋原生例外：** 禁止直接向外拋出 `Exception`、`ArgumentException`、`InvalidOperationException`、`NullReferenceException` 等原生系統例外。
3. **避免重複包裝：**
   * `catch (GDException ex)`：記錄 `(ex, inputParams)` 後，直接執行 `throw;` 保留原始堆疊與錯誤碼向上傳遞。
   * `catch (Exception ex)`：記錄 `(ex, inputParams)` 後，包裝為 `throw new GDException(GDExCode.XXX, ex);`（保留 `innerException` 與明確錯誤碼）。
4. **全域攔截出口：** `Controller` 拋出的 `GDException` 統一由 `GlobalExceptionMiddleware` 攔截並轉換為標準 `ResponseEntity` 回傳（包含對應的 `GDExCode`、`Message` 與 `ExecTime`）。

### 4.3 鐵律 C：優先採用 `gd.Util` 工具類別進行所有邏輯判斷

撰寫任何空值檢核、字串檢查、集合判斷、日期格式化或 HTTP IP 解析前，**必須優先檢索並呼叫 `gd.Util` 既有方法**，禁止重複造輪子。

#### 目前 `gd.Util` 可用工具方法總表

| 工具類別 | 方法簽章 | 功能說明 | 禁止寫法（應改用 `gd.Util`） |
| :--- | :--- | :--- | :--- |
| `gd.Util.Profiler` | `new Profiler(string targetClzName)`<br>`StartLog(string msg)`<br>`StopLog(string msg)`<br>`Stop()` / `ExecutionTime` | 方法起訖日誌與毫秒執行時間量測 | 自行建立 `Stopwatch` 手組耗時字串 |
| `gd.Util.Util` | `Util.IsEmpty(string? str)` | 檢查字串是否為 null 或空白 | `string.IsNullOrWhiteSpace(str)` |
| `gd.Util.Util` | `Util.IsEmpty<T>(List<T> list)` | 檢查 `List<T>` 是否為 null 或無元素 | `list == null \|\| list.Count == 0` |
| `gd.Util.Util` | `Util.IsEmpty(DictionaryBase dict)` | 檢查 `DictionaryBase` 是否為 null 或無元素 | `dict == null \|\| dict.Count == 0` |
| `gd.Util.StringUtil` | `StringUtil.IsNullOrWhiteSpace(string? str)` | 檢查字串是否為 null 或空白 | 直接散落手寫空字串多重判斷 |
| `gd.Util.DateTimeUtil` | `DateTimeUtil.Format2ROCDate(DateTime? dt)` | 轉換日期為中華民國年格式（`YYY年/M月/D日`） | 手動減 `1911` 拼接民國年 |
| `gd.Util.DateTimeUtil` | `DateTimeUtil.FormatDateTime(DateTime? dt, string format = "yyyy-MM-dd HH:mm:ss")` | 依指定格式格式化日期（null 預設取 `DateTime.Now`） | 重複手寫 null fallback + `ToString(...)` |
| `gd.Util.HttpUtil` | `HttpUtil.GetClientIp(HttpContext? context)` | 依序自 `X-Forwarded-For`、`X-Real-IP`、`RemoteIpAddress` 解析並正規化用戶端真實 IP | 直接讀取 `HttpContext.Connection.RemoteIpAddress` |

> **擴充原則：** 若確認 `gd.Util` 尚未提供某項通用判斷（例如身分證字號、Email、URL、手機格式驗證等），應先於 `gd.Util` 新增對應工具方法並補齊單元測試，再由各服務統一呼叫，禁止於個別 Service 中私自複製貼上 Regex 或 Helper。

---

## 5. 相依性注入 (DI) 與自動註冊規範

本專案透過 `gd.Extensions.ServiceCollectionExtensions.AddNamespaceComponents(...)` 採行「約定優於組態（Convention over Configuration）」自動註冊服務：

1. **命名配對鐵律：** 凡置於掃描命名空間（如 `*.Services`、`*.Repositories`、`*.Proxies`）下的非抽象類別 `XxxService`，必須實作完全同名的介面 `IXxxService`（即 `I{ClassName}`），方能自動完成註冊。
2. **註冊方式：** 於 `Program.cs` 透過 `AddNamespaceComponents` 批次掃描註冊；唯有具特殊建構需求（例如 Typed `HttpClient` 搭配 Polly 彈性策略）的 `Proxy` 類別，才於 `Program.cs` 使用 `AddHttpClient<I*Proxy, *Proxy>()` 顯式註冊。
3. **生命週期選擇：**
   * `Scoped`（預設）：與單一 HTTP 請求生命週期一致的 Service、Repository（特別是相依 `DbContext` 者）。
   * `Singleton`：無狀態純計算服務、快取連線池管理員（如 Redis `IConnectionMultiplexer`）、預編譯 Regex 驗證器。
   * **嚴禁 Captive Dependency：** 禁止在 `Singleton` 服務中直接注入 `Scoped` 服務（如 `DbContext`）。

---

## 6. 可觀測性、ECS 日誌與 PII 遮罩政策

### 6.1 結構化日誌格式
* **後端 (.NET)：** 使用 `Elastic.CommonSchema.Serilog` 輸出單行 NDJSON（ECS 標準），由 Grafana Alloy / Filebeat 收集至 Elasticsearch。
* **前端 BFF (Nuxt 3)：** 使用 `@elastic/ecs-pino-format` 搭配 Pino 輸出單行 NDJSON。
* **TraceId 串聯：** 所有請求須透過 Middleware 擷取或產生 `trace.id`（W3C Trace Context / `Activity.Current?.TraceId`），並於下游 HTTP 呼叫透過 `Proxy` 自動轉傳標頭。
* **結構化參數占位符：** 記錄日誌時必須使用結構化範本（例如 `_logger.LogInformation("{Log} Input={@Input}", profiler.StartLog(...), input)`），避免純字串串接導致搜尋欄位失效。

### 6.2 PII 與敏感資料處理政策（嚴格範圍界定）

為兼顧跨服務稽核追蹤與快速問題排查，敏感資料遮罩範圍**嚴格限定如下**：

* **必須完全遮罩為 `"[REDACTED]"`（僅限以下兩類）：**
  1. **密碼欄位：** `password`、`pwd`、`passwd`、`newPassword`、`oldPassword`、`confirmPassword` 等。
  2. **信用卡資訊：** `creditCard`、`cardNumber`、`cvv`、`cvc` 等。
* **必須完整記錄（嚴禁遮罩或截斷）：**
  * 除上述兩類欄位外，其餘所有資料皆須完整記錄於日誌中，包含：**Bearer Token、JWT、JWE、API Key、`Authorization` 標頭、身分證字號、手機號碼、Email、姓名，以及完整的 Request / Response DTO**。
* **實作注意事項：** 記錄含密碼或卡號的 DTO 前，必須透過統一的脫敏投影或 Serilog Destructuring Policy 將指定欄位替換為 `"[REDACTED]"`，絕不可將未遮罩的密碼或卡號寫入任何日誌。

---

## 7. 各分層標準實作範本 (DO / DON'T)

### 7.1 Controller 層 (`Backend.Api/Controllers/`)

* **DO：** 保持精簡，只負責 `StartLog` -> 使用 `gd.Util` 檢核輸入 -> 呼叫單一 `Service` -> 計算 `ExecTime` 並封裝為 `gd.Core.ResponseEntity` -> `StopLog` -> 回傳。
* **DON'T：** 嚴禁直接注入 `DbContext`、`I*Repository`、`I*Proxy` 或 `HttpClient`；嚴禁撰寫商業規則。

```csharp
using Backend.Core.Interfaces.Services;
using Backend.Core.Models;
using gd.Core;
using gd.Util;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class RoutePolicyController : ControllerBase
{
    private readonly ILogger<RoutePolicyController> _logger;
    private readonly IRoutePolicyService _routePolicyService;

    public RoutePolicyController(
        ILogger<RoutePolicyController> logger,
        IRoutePolicyService routePolicyService)
    {
        _logger = logger;
        _routePolicyService = routePolicyService;
    }

    [HttpPost("resolve")]
    public async Task<ResponseEntity> ResolveAsync(
        [FromBody] RequestEntity request,
        CancellationToken ct)
    {
        var profiler = new Profiler(nameof(RoutePolicyController));
        var inputParams = new { Method = nameof(ResolveAsync), Request = request };
        _logger.LogInformation("{ProfilerLog} Input={@Input}", profiler.StartLog(nameof(ResolveAsync)), inputParams);

        try
        {
            if (request is null || request.Body is null)
            {
                throw new GDException(GDExCode.InvalidInput);
            }

            var result = await _routePolicyService.ResolvePolicyAsync(request, ct);

            profiler.Stop();
            var response = new ResponseEntity(result, GDExCode.Success, profiler.ExecutionTime);
            _logger.LogInformation(
                "{ProfilerLog} Input={@Input} Output={@Output}",
                profiler.StopLog(nameof(ResolveAsync)),
                inputParams,
                response);

            return response;
        }
        catch (GDException ex)
        {
            _logger.LogError(
                ex,
                "{ProfilerLog} Input={@Input}",
                profiler.StopLog(nameof(ResolveAsync)),
                inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "{ProfilerLog} Input={@Input}",
                profiler.StopLog(nameof(ResolveAsync)),
                inputParams);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }
}
```

### 7.2 Service 層 (`Backend.Core/Services/`)

* **DO：** 編排 `I*Repository` 與 `I*Proxy`，優先呼叫 `gd.Util` 進行邏輯驗證；違反業務規則時直接拋出 `new GDException(GDExCode.XXX)`；在所有回傳點（含 Early Return）前記錄輸入與輸出。
* **DON'T：** 禁止直接相依 EF Core、SQL 語法、`HttpClient` 或 ASP.NET Core `HttpContext`。

```csharp
using Backend.Core.Interfaces.Proxies;
using Backend.Core.Interfaces.Repositories;
using Backend.Core.Interfaces.Services;
using Backend.Core.Models;
using gd.Core;
using gd.Util;
using Microsoft.Extensions.Logging;

namespace Backend.Core.Services;

public class RoutePolicyService : IRoutePolicyService
{
    private readonly ILogger<RoutePolicyService> _logger;
    private readonly IRoutePolicyRepository _routePolicyRepository;
    private readonly IAuthCenterProxy _authCenterProxy;

    public RoutePolicyService(
        ILogger<RoutePolicyService> logger,
        IRoutePolicyRepository routePolicyRepository,
        IAuthCenterProxy authCenterProxy)
    {
        _logger = logger;
        _routePolicyRepository = routePolicyRepository;
        _authCenterProxy = authCenterProxy;
    }

    public async Task<ResolvedRouteDto> ResolvePolicyAsync(
        string pathPrefix,
        string bearerToken,
        CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(RoutePolicyService));
        var inputParams = new { Method = nameof(ResolvePolicyAsync), PathPrefix = pathPrefix, BearerToken = bearerToken };
        _logger.LogInformation("{ProfilerLog} Input={@Input}", profiler.StartLog(nameof(ResolvePolicyAsync)), inputParams);

        try
        {
            if (Util.IsEmpty(pathPrefix))
            {
                throw new GDException(GDExCode.InvalidInput);
            }

            var policy = await _routePolicyRepository.GetByPathPrefixAsync(pathPrefix, ct);
            if (policy is null)
            {
                throw new GDException(GDExCode.NotFound);
            }

            if (!policy.RequireAuth)
            {
                var publicResult = new ResolvedRouteDto(policy.TargetCluster, null);
                _logger.LogInformation(
                    "{ProfilerLog} Input={@Input} Output={@Output}",
                    profiler.StopLog(nameof(ResolvePolicyAsync)),
                    inputParams,
                    publicResult);
                return publicResult;
            }

            if (Util.IsEmpty(bearerToken))
            {
                throw new GDException(GDExCode.Unauthorized);
            }

            var userProfile = await _authCenterProxy.ValidateTokenAsync(bearerToken, ct);
            var authedResult = new ResolvedRouteDto(policy.TargetCluster, userProfile);

            _logger.LogInformation(
                "{ProfilerLog} Input={@Input} Output={@Output}",
                profiler.StopLog(nameof(ResolvePolicyAsync)),
                inputParams,
                authedResult);
            return authedResult;
        }
        catch (GDException ex)
        {
            _logger.LogError(ex, "{ProfilerLog} Input={@Input}", profiler.StopLog(nameof(ResolvePolicyAsync)), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{ProfilerLog} Input={@Input}", profiler.StopLog(nameof(ResolvePolicyAsync)), inputParams);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }
}
```

### 7.3 Repository 層 (`Backend.Infrastructure/Repositories/`)

* **DO：** 僅操作 MSSQL（EF Core / Dapper）或 Redis；捕捉所有資料庫／快取例外後先記錄 `(ex, inputParams)` 再轉拋 `GDException`。
* **DON'T：** 禁止在 Repository 中呼叫外部 HTTP API 或包含跨領域商業規則。

```csharp
using Backend.Core.Entities;
using Backend.Core.Interfaces.Repositories;
using gd.Core;
using gd.Util;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Backend.Infrastructure.Repositories;

public class RoutePolicyRepository : IRoutePolicyRepository
{
    private readonly ILogger<RoutePolicyRepository> _logger;
    private readonly AppDbContext _dbContext;

    public RoutePolicyRepository(
        ILogger<RoutePolicyRepository> logger,
        AppDbContext dbContext)
    {
        _logger = logger;
        _dbContext = dbContext;
    }

    public async Task<RoutePolicy?> GetByPathPrefixAsync(string pathPrefix, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(RoutePolicyRepository));
        var inputParams = new { Method = nameof(GetByPathPrefixAsync), PathPrefix = pathPrefix };
        _logger.LogInformation("{ProfilerLog} Input={@Input}", profiler.StartLog(nameof(GetByPathPrefixAsync)), inputParams);

        try
        {
            var entity = await _dbContext.RoutePolicies
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.PathPrefix == pathPrefix, ct);

            _logger.LogInformation(
                "{ProfilerLog} Input={@Input} Output={@Output}",
                profiler.StopLog(nameof(GetByPathPrefixAsync)),
                inputParams,
                entity);
            return entity;
        }
        catch (GDException ex)
        {
            _logger.LogError(ex, "{ProfilerLog} Input={@Input}", profiler.StopLog(nameof(GetByPathPrefixAsync)), inputParams);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{ProfilerLog} Input={@Input}", profiler.StopLog(nameof(GetByPathPrefixAsync)), inputParams);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }
}
```

### 7.4 Proxy 層 (`Backend.Infrastructure/Proxies/`)

* **DO：** 透過 `IHttpClientFactory`（或 Typed Client）發起外部呼叫；將第三方回應映射為 `Backend.Core/Models/` 內部 DTO；將逾時（`TaskCanceledException`）與通訊錯誤（`HttpRequestException`）轉換為對應 `GDExCode` 的 `GDException`。
* **DON'T：** 禁止直接 `new HttpClient()`；禁止存取 `DbContext`；禁止將外部原始 JSON 直接回傳至 `Controller`。

```csharp
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Backend.Core.Interfaces.Proxies;
using Backend.Core.Models;
using gd.Core;
using gd.Util;
using Microsoft.Extensions.Logging;

namespace Backend.Infrastructure.Proxies;

public class AuthCenterProxy : IAuthCenterProxy
{
    private readonly ILogger<AuthCenterProxy> _logger;
    private readonly HttpClient _httpClient;

    public AuthCenterProxy(
        ILogger<AuthCenterProxy> logger,
        HttpClient httpClient)
    {
        _logger = logger;
        _httpClient = httpClient;
    }

    public async Task<UserProfileDto> ValidateTokenAsync(string bearerToken, CancellationToken ct = default)
    {
        var profiler = new Profiler(nameof(AuthCenterProxy));
        var inputParams = new { Method = nameof(ValidateTokenAsync), BearerToken = bearerToken };
        _logger.LogInformation("{ProfilerLog} Input={@Input}", profiler.StartLog(nameof(ValidateTokenAsync)), inputParams);

        try
        {
            using var requestMessage = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
            requestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

            using var responseMessage = await _httpClient.SendAsync(requestMessage, ct);
            if (!responseMessage.IsSuccessStatusCode)
            {
                throw new GDException(GDExCode.Unauthorized);
            }

            var profile = await responseMessage.Content.ReadFromJsonAsync<UserProfileDto>(cancellationToken: ct);
            if (profile is null)
            {
                throw new GDException(GDExCode.UnexpectedDataFormat);
            }

            _logger.LogInformation(
                "{ProfilerLog} Input={@Input} Output={@Output}",
                profiler.StopLog(nameof(ValidateTokenAsync)),
                inputParams,
                profile);
            return profile;
        }
        catch (GDException ex)
        {
            _logger.LogError(ex, "{ProfilerLog} Input={@Input}", profiler.StopLog(nameof(ValidateTokenAsync)), inputParams);
            throw;
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "{ProfilerLog} Input={@Input}", profiler.StopLog(nameof(ValidateTokenAsync)), inputParams);
            throw new GDException(GDExCode.Timeout, ex);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "{ProfilerLog} Input={@Input}", profiler.StopLog(nameof(ValidateTokenAsync)), inputParams);
            throw new GDException(GDExCode.ServiceUnavailable, ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{ProfilerLog} Input={@Input}", profiler.StopLog(nameof(ValidateTokenAsync)), inputParams);
            throw new GDException(GDExCode.InternalServerError, ex);
        }
    }
}
```

### 7.5 全域例外處理 Middleware (`Backend.Api/Middlewares/`)

所有未於 Controller 消化之 `GDException` 與非預期例外，統一由 `GlobalExceptionMiddleware` 攔截，並封裝成標準 `gd.Core.ResponseEntity` 回傳，確保全系統錯誤格式一致：

```csharp
using gd.Core;
using gd.Util;

namespace Backend.Api.Middlewares;

public class GlobalExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionMiddleware> _logger;

    public GlobalExceptionMiddleware(
        RequestDelegate next,
        ILogger<GlobalExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var profiler = new Profiler(nameof(GlobalExceptionMiddleware));

        try
        {
            await _next(context);
        }
        catch (GDException ex)
        {
            profiler.Stop();
            var errorCode = !Util.IsEmpty(ex.ErrorCode)
                ? ex.ErrorCode!
                : ex.ExceptionCode?.Code ?? GDExCode.UnknownError.Code;

            _logger.LogError(ex, "{ProfilerLog} Path={Path} ErrorCode={ErrorCode}",
                profiler.StopLog(nameof(InvokeAsync)), context.Request.Path, errorCode);

            var response = new ResponseEntity(null, errorCode, ex.Message, profiler.ExecutionTime);
            context.Response.StatusCode = StatusCodes.Status200OK; // 或依系統約定映射對應 HTTP Status
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(response);
        }
        catch (Exception ex)
        {
            profiler.Stop();
            _logger.LogError(ex, "{ProfilerLog} Path={Path} UnhandledException",
                profiler.StopLog(nameof(InvokeAsync)), context.Request.Path);

            var response = new ResponseEntity(null, GDExCode.UnknownError, profiler.ExecutionTime);
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(response);
        }
    }
}
```

---

## 8. 資料庫、快取與 HTTP 彈性容錯規範

### 8.1 非同步與 `CancellationToken`
* 所有 I/O 操作（DB、Redis、HTTP、檔案）**一律使用 `async / await`**；嚴禁呼叫 `.Result`、`.Wait()` 或 `.GetAwaiter().GetResult()` 以避免執行緒死鎖（Deadlock）。
* 所有公開非同步方法皆應接受 `CancellationToken ct = default` 並一路傳遞至底層 EF Core / Dapper / `HttpClient` 呼叫。

### 8.2 資料庫存取 (MSSQL 2022 / EF Core / Dapper)
* **防範 SQL Injection：** 使用 Dapper 或原生 SQL 時，**嚴禁字串插值拼接查詢條件**，必須全面使用參數化查詢（Parameterized Queries）。
* **查詢效能：** 唯讀查詢一律加上 `.AsNoTracking()`；禁止在迴圈內查詢資料庫（避免 N+1 問題）；列表查詢必須強制分頁（`Skip` / `Take` 或 Keyset Pagination）。
* **交易邊界：** 跨多張資料表的寫入必須包覆於明確交易（Transaction）內，並確保失敗時完整 Rollback。

### 8.3 Redis Sentinel 快取規範
* **連線管理：** `IConnectionMultiplexer` 必須以 `Singleton` 生命週期注入，禁止每次請求重新建立連線，並透過 Sentinel 組態自動支援 Master-Slave 故障轉移。
* **Key 命名慣例：** 採用冒號分隔之階層式命名：`{system}:{module}:{entity}:{id}`（例如 `ssoproxy:session:token:{hash}`）。
* **強制設定 TTL：** 所有寫入 Redis 的 Key 都必須設定合理的過期時間（TTL），防止記憶體無限膨脹。

### 8.4 HTTP 彈性容錯 (`Microsoft.Extensions.Http.Resilience`)
* 所有對外部服務發起請求的 `Proxy` 必須於 `Program.cs` 透過 `AddHttpClient<I*Proxy, *Proxy>()` 並搭配 `.AddStandardResilienceHandler()`（或客製化重試、單次嘗試逾時、總逾時、熔斷策略）進行設定。
* **冪等性保護：** 僅對具冪等性（Idempotent）之請求（如 `GET`、帶冪等鍵之請求）啟用自動重試，避免非冪等寫入造成重複交易。

---

## 9. 前端與 BFF 開發規範 (Nuxt 3 / Vue 3 / TypeScript)

### 9.1 分層與資料流規範
* **Nitro BFF (`frontend/server/api/`)：**
  * 負責與後端 `.NET API` 通訊、組裝 `RequestEntity` 與解析 `ResponseEntity`，並使用 `frontend/server/utils/` 封裝的 Pino ECS Logger 記錄結構化日誌。
  * **嚴禁**在 Nitro Server 內直接連線 MSSQL 或 Redis。
* **Composables (`frontend/composables/use*.ts`)：**
  * 統一封裝對 `/api/*` 的呼叫、Loading 狀態、錯誤處理（判斷 `response.header.code === '00-000'`）與型別轉換。
* **純 UI 元件 (`frontend/components/`)：**
  * 僅透過 `defineProps` 與 `defineEmits` 處理介面呈現與事件通知，**嚴禁在元件內直接呼叫 `fetch` / `$fetch` / `useFetch`**。

### 9.2 TypeScript 與 Vue 3 寫作規範
* 啟用 TypeScript `strict: true`，**嚴禁使用 `any`**（不確定型別請使用 `unknown` 搭配 Type Guard）。
* 一律使用 `<script setup lang="ts">` 語法，縮排維持 **4 格空白**。
* 所有與後端通訊之資料型別必須對齊 `RequestEntity<TBody>` 與 `ResponseEntity<TBody>`，禁止任意擴充未定義之頂層回應欄位。

```typescript
// frontend/composables/useRoutePolicy.ts
import type { RequestEntity, ResponseEntity } from '~/types/api';

export interface ResolveRoutePayload {
    pathPrefix: string;
}

export interface ResolvedRouteDto {
    targetCluster: string;
}

export function useRoutePolicy() {
    const loading = ref(false);
    const errorMessage = ref<string | null>(null);

    async function resolvePolicy(pathPrefix: string): Promise<ResolvedRouteDto | null> {
        loading.value = true;
        errorMessage.value = null;

        try {
            const payload: RequestEntity<ResolveRoutePayload> = {
                header: {},
                body: { pathPrefix }
            };

            const res = await $fetch<ResponseEntity<ResolvedRouteDto>>('/api/route-policy/resolve', {
                method: 'POST',
                body: payload
            });

            if (res.header.code !== '00-000') {
                errorMessage.value = res.header.message;
                return null;
            }

            return res.body;
        }
        finally {
            loading.value = false;
        }
    }

    return {
        loading,
        errorMessage,
        resolvePolicy
    };
}
```

---

## 10. 單元測試與整合測試規範

* **測試框架：** 後端使用 `xUnit` + `Moq`（專案置於 `tests/` 或 `*.Tests`）；前端使用 `Vitest`。
* **測試命名慣例：** `MethodName_Scenario_ExpectedResult`（例如 `ResolvePolicyAsync_WhenPathPrefixIsEmpty_ThrowsGDExceptionWithInvalidInput`）。
* **結構規範：** 一律遵循 **AAA（Arrange / Act / Assert）** 三段式結構，單一測試僅驗證一個明確行為。
* **必測情境：**
  1. 正常成功路徑（驗證回傳值與 `GDExCode.Success`）。
  2. 輸入檢核失敗與邊界值（驗證拋出正確 `GDExCode` 的 `GDException`）。
  3. 外部依賴異常（DB 例外、HTTP 逾時或失敗時，驗證已正確轉換為 `GDException` 且未裸拋原生例外）。
  4. PII 遮罩邏輯（驗證密碼與信用卡號確實遮罩為 `"[REDACTED]"`，且其餘欄位完整保留）。

---

## 11. Git 工作流程與 Code Review 檢核清單

### 11.1 Branch 與 Commit 規範
* **分支命名：** `feature/<ticket-id>-<short-desc>`、`fix/<ticket-id>-<short-desc>`、`refactor/<short-desc>`、`docs/<short-desc>`。
* **Commit 訊息（Conventional Commits + 繁體中文說明）：**
  * 格式：`<type>(<scope>): <繁體中文簡短摘要>`
  * 類型：`feat`、`fix`、`refactor`、`perf`、`test`、`docs`、`chore`
  * 範例：`feat(auth): 整合 RequestEntity 與 ResponseEntity 統一回應封裝`

### 11.2 Pull Request Code Review 檢核清單

審查者與送審者於合併前必須逐項確認：

- [ ] **縮排與格式：** 全部使用 **4 格空白（4 spaces）**，無 Tab 字元；檔案命名與副檔名正確。
- [ ] **架構邊界：** 嚴格遵守 `Controller -> Service -> Repository / Proxy`，無跨層直接相依。
- [ ] **API 契約：** 所有 REST API 統一使用 `gd.Core.RequestEntity` 與 `gd.Core.ResponseEntity`。
- [ ] **鐵律 A（Profiler）：** 所有公開與商業邏輯方法皆於進入點呼叫 `StartLog`，每個 `return`（含 Early Return）與 `catch` 皆記錄原始傳入參數與輸出／例外。
- [ ] **鐵律 B（GDException）：** 全系統無裸拋原生例外，已為 `GDException` 者無重複包裝。
- [ ] **鐵律 C（`gd.Util`）：** 所有字串／集合空值檢查、日期格式與 IP 取得皆優先呼叫 `gd.Util`，未重複造輪子。
- [ ] **PII 遮罩政策：** 僅遮罩密碼與信用卡號／CVV 為 `"[REDACTED]"`；Token、個資與完整 DTO 均完整記錄未誤遮罩。
- [ ] **非同步與容錯：** 全程 `async/await` 傳遞 `CancellationToken`，外部 HTTP 呼叫皆透過 `IHttpClientFactory` 與 Polly 彈性策略。
- [ ] **測試與建置：** `dotnet build` / `dotnet test`（或前端 `vitest` / `typecheck`）全數通過，且未提交硬編碼密鑰或 `.env` 機密設定。
