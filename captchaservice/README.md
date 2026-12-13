# captchaservice — 獨立圖形驗證碼微服務

`captchaservice` 是一套獨立部署的 .NET 10 無狀態圖形驗證碼微服務，採用「**公開產生、內部驗證**」的混合網路邊界架構，支援多系統（`AppId`）與多情境（`Scene`）完全隔離，供 `ssoproxy` 與其他內部／外部 Web 系統統一接入。

## 核心特色

- **混合網路邊界**：
  - 公開產生端點（`POST /captcha/api/v1/challenges`）經由 Nginx 對外提供瀏覽器直接取得與重整圖片，受動態 CORS 白名單與雙層限流保護（Nginx IP `limit_req` + 應用層 Redis Lua IP / `AppId` 限流）。
  - 驗證校驗端點（`POST /internal/v1/challenges/verify`）僅開放內部網路呼叫（Nginx 對 `/captcha/internal/` 回傳 `403`），強制檢核 `X-Api-Key`（常數時間比對）與 `AppId` 一致性。
- **升級版純 C# 零依賴繪圖引擎**：無需系統字型、無 C++ 原生庫與商業授權疑慮，完全相容 Alpine Linux 與離線／氣隙部署，支援 **英數文字（`Alphanumeric`）** 與 **簡易算術題（`Math`）**，內建 7x9 字形、每字元隨機旋轉錯切、正弦波紋扭曲、貝茲干擾曲線與噪點。
- **嚴格一次性驗證與 Fail-Closed**：答案以 `SHA-256("{appId}:{scene}:{captchaId}:{normalizedAnswer}")` 存入 Redis Sentinel（`captcha:*` 命名空間隔離），驗證時使用原子 `GETDEL`（無論對錯立即失效），防止重放與暴力猜測。
- **零資料庫相依**：所有多系統設定透過 `appsettings.json` 與環境變數驅動，啟動快速且支援 Active-Active 水平擴展。

---

## 整體互動時序圖 (Sequence Diagram)

```mermaid
sequenceDiagram
    autonumber
    actor Browser as 瀏覽器 / WebView
    participant Nginx as F5 / Nginx LB<br/>(IP 限流 + 阻斷 internal)
    participant AppBE as 接入系統後端<br/>(ssoproxy / Java / C# 系統)
    participant Captcha as captchaservice<br/>(獨立圖形驗證碼服務)
    participant Redis as Redis Sentinel<br/>(captcha:* 隔離區)

    rect rgb(240, 248, 255)
        Note over Browser,Redis: 階段一：前端公開取得／點擊重整圖形驗證碼
        Browser->>Nginx: POST /captcha/api/v1/challenges<br/>{ header: {}, body: { appId, scene } }
        Nginx->>Nginx: 第一層 IP limit_req 檢查
        Nginx->>Captcha: 轉發 POST /api/v1/challenges (+ X-Forwarded-For)
        Captcha->>Captcha: 檢核 appId / scene 白名單與 CORS
        Captcha->>Redis: Lua 腳本檢查第二層限流 (IP & AppId)
        Redis-->>Captcha: 未超限
        Captcha->>Captcha: 產生題目與 128-bit captchaId + 計算雜湊
        Captcha->>Redis: SET captcha:challenge:{appId}:{scene}:{id} {hash} EX {ttl}
        Redis-->>Captcha: OK
        Captcha->>Captcha: 純 C# 繪製 PNG 並轉 Base64 Data URL
        Captcha-->>Browser: 200 OK ResponseEntity<br/>{ captchaId, imageDataUrl, expiresInSeconds, challengeType }
    end

    rect rgb(255, 248, 240)
        Note over Browser,Redis: 階段二：使用者送出表單，後端透過內網一次性校驗
        Browser->>AppBE: POST /login (username, password, captchaId, captchaInput)
        AppBE->>Captcha: POST http://sso-poc-captcha:8080/internal/v1/challenges/verify<br/>Header: X-Api-Key<br/>Body: { header: {}, body: { appId, scene, captchaId, userInput } }
        Captcha->>Captcha: ApiKeyAuthFilter 常數時間驗金鑰 + 比對 AppId 一致性
        Captcha->>Redis: GETDEL captcha:challenge:{appId}:{scene}:{captchaId}
        Redis-->>Captcha: storedHashHex (或 null，已立即刪除)
        Captcha->>Captcha: 正規化輸入 + SHA-256 + FixedTimeEquals 比對
        Captcha-->>AppBE: 200 OK ResponseEntity<br/>(通過: code=00-000, verified=true / 失敗: code=CAP-004, verified=false)

        alt verified == true
            AppBE->>AppBE: 接續執行業務邏輯（如帳密驗證、核發 Token）
            AppBE-->>Browser: 登入成功
        else verified == false
            AppBE-->>Browser: 提示「圖形驗證碼錯誤或已過期」，前端重新取圖
        else 服務逾時 / 503 / 非預期錯誤 (Fail-Closed)
            AppBE-->>Browser: 拒絕登入並提示「驗證碼服務暫時無法使用，請稍後再試」
        end
    end
```

---

## API 規格速查

所有業務 API 均遵循 `gd.Core.RequestEntity` / `gd.Core.ResponseEntity` 標準 JSON 契約（camelCase）。

### 1. 產生圖形驗證碼（公開端點）

- **對外路徑（經 Nginx）**：`POST /captcha/api/v1/challenges`
- **服務內部路徑**：`POST /api/v1/challenges`
- **Response Headers**：`Cache-Control: no-store, no-cache, max-age=0`、`Pragma: no-cache`（限流 429 時附加 `Retry-After`）

**Request Body：**
```json
{
  "header": {},
  "body": {
    "appId": "ssoproxy",
    "scene": "login"
  }
}
```
> `scene` 可省略；省略時自動套用該 `appId` 的 `DefaultScene`。

**Response Body（`200 OK`）：**
```json
{
  "header": {
    "code": "00-000",
    "message": "成功",
    "execTime": 6.2
  },
  "body": {
    "captchaId": "a3f5e9c1b2d448e9910fa8c7e12d3b44",
    "imageDataUrl": "data:image/png;base64,iVBORw0KGgoAAA...",
    "expiresInSeconds": 180,
    "challengeType": "Alphanumeric"
  }
}
```

### 2. 一次性驗證校驗（內部端點）

- **內部路徑**：`POST http://sso-poc-captcha:8080/internal/v1/challenges/verify`
- **必填 Header**：`X-Api-Key: <your-app-api-key>`
- **網路限制**：僅供內部網路呼叫，Nginx 會直接以 `403` 阻斷外部存取 `/captcha/internal/*`。

**Request Body：**
```json
{
  "header": {},
  "body": {
    "appId": "ssoproxy",
    "scene": "login",
    "captchaId": "a3f5e9c1b2d448e9910fa8c7e12d3b44",
    "userInput": "7K9P"
  }
}
```

**Response Body（驗證通過 — `200 OK`）：**
```json
{
  "header": {
    "code": "00-000",
    "message": "成功",
    "execTime": 2.4
  },
  "body": {
    "verified": true
  }
}
```

**Response Body（答案錯誤／已過期／不存在／已消耗 — `200 OK`）：**
```json
{
  "header": {
    "code": "CAP-004",
    "message": "圖形驗證碼無效或已過期",
    "execTime": 1.9
  },
  "body": {
    "verified": false
  }
}
```

### 3. 健康檢查（內部端點）

- **內部路徑**：`GET /health` -> `200 OK` `{ "status": "Healthy" }`

### 4. 錯誤碼對照表

| Error Code | HTTP Status | 說明 |
| :--- | :--- | :--- |
| `00-000` | `200 OK` | 成功（產生成功或驗證通過） |
| `CAP-001` | `400 Bad Request` | `appId` 空白、未註冊或已停用 |
| `CAP-002` | `400 Bad Request` | `scene` 不在該系統允許清單內 |
| `CAP-003` | `429 Too Many Requests` | 超過 IP 或 `AppId` 限流配額（附帶 `Retry-After` 秒數） |
| `CAP-004` | `200 OK` | 驗證碼無效、答錯、已過期或已消耗（`body.verified = false`） |
| `CAP-005` | `401 Unauthorized` | 缺少或無效的 `X-Api-Key` |
| `CAP-006` | `403 Forbidden` | `X-Api-Key` 所屬 `AppId` 與請求 `body.appId` 不符或系統已停用 |
| `CAP-007` | `400 Bad Request` | 請求 JSON 格式不合法或缺少 `body` |
| `CAP-008` | `503 Service Unavailable` | Redis 快取暫時無法使用（呼叫端須 Fail-Closed） |
| `CAP-009` | `500 Internal Server Error` | PNG 圖片繪製失敗 |
| `99-999` | `500 Internal Server Error` | 未預期系統錯誤 |

---

## 整合範例程式碼 (Sample Code)

### 1. HTML + JavaScript（前端取得／重整驗證碼）

前端頁面開啟時自動載入驗證碼，點擊圖片可即時重整，表單提交時將 `captchaId` 與 `captchaInput` 一併送給自家後端驗證。

```html
<!DOCTYPE html>
<html lang="zh-Hant">
<head>
  <meta charset="UTF-8" />
  <title>系統登入（整合圖形驗證碼）</title>
  <style>
    .captcha-row { display: flex; align-items: center; gap: 10px; margin: 12px 0; }
    .captcha-img { width: 160px; height: 52px; border: 1px solid #ccc; border-radius: 4px; cursor: pointer; }
    .captcha-error { color: #c62828; font-size: 0.875rem; margin-top: 4px; }
    .hidden { display: none; }
  </style>
</head>
<body>
  <form id="loginForm" action="/api/login" method="post">
    <div>
      <label for="username">帳號</label>
      <input id="username" name="username" type="text" required autocomplete="username" />
    </div>
    <div>
      <label for="password">密碼</label>
      <input id="password" name="password" type="password" required autocomplete="current-password" />
    </div>

    <div class="captcha-row">
      <input id="captchaInput" name="captchaInput" type="text" placeholder="請輸入驗證碼"
             maxlength="8" required autocomplete="off" />
      <img id="captchaImage"
           class="captcha-img"
           alt="圖形驗證碼"
           title="點擊重新整理驗證碼"
           data-captcha-endpoint="/captcha/api/v1/challenges"
           data-captcha-app-id="ssoproxy"
           data-captcha-scene="login" />
    </div>
    <div id="captchaError" class="captcha-error hidden"></div>

    <!-- 僅送出不透明識別碼 captchaId，切勿由前端驗證答案 -->
    <input id="captchaId" name="captchaId" type="hidden" value="" />
    <button type="submit">登入</button>
  </form>

  <script>
    (function () {
      "use strict";

      async function refreshCaptcha(shouldFocusInput) {
        const img = document.getElementById("captchaImage");
        const idInput = document.getElementById("captchaId");
        const textInput = document.getElementById("captchaInput");
        const errBox = document.getElementById("captchaError");

        const endpoint = img.dataset.captchaEndpoint;
        const appId = img.dataset.captchaAppId;
        const scene = img.dataset.captchaScene;

        try {
          const response = await fetch(endpoint, {
            method: "POST",
            cache: "no-store",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({
              header: {},
              body: { appId: appId, scene: scene }
            })
          });

          if (response.status === 429) {
            idInput.value = "";
            errBox.textContent = "驗證碼請求過於頻繁，請稍後再點擊圖片重試。";
            errBox.classList.remove("hidden");
            return;
          }

          if (!response.ok) {
            throw new Error("HTTP " + response.status);
          }

          const payload = await response.json();
          if (!payload.header || payload.header.code !== "00-000" || !payload.body) {
            throw new Error("Invalid ResponseEntity");
          }

          idInput.value = payload.body.captchaId;
          img.src = payload.body.imageDataUrl;
          textInput.value = "";
          if (shouldFocusInput) {
            textInput.focus();
          }
          errBox.textContent = "";
          errBox.classList.add("hidden");
        } catch (_err) {
          idInput.value = "";
          errBox.textContent = "驗證碼載入失敗，請點擊圖片重試或稍後再試。";
          errBox.classList.remove("hidden");
        }
      }

      document.addEventListener("DOMContentLoaded", function () {
        const img = document.getElementById("captchaImage");
        img.addEventListener("click", function () { refreshCaptcha(true); });
        refreshCaptcha(false);
      });
    })();
  </script>
</body>
</html>
```

---

### 2. C# (.NET 8 / .NET 10) — 後端內部驗證範例

> 實際運作範例亦可直接參考 [ssoproxy/Proxy/CaptchaServiceProxy.cs](../ssoproxy/Proxy/CaptchaServiceProxy.cs)。

#### DI 註冊（`Program.cs`）
```csharp
builder.Services.AddHttpClient("CaptchaService", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["CaptchaService:InternalBaseUrl"]!);
    client.Timeout = TimeSpan.FromSeconds(3); // 逾時即 Fail-Closed，切勿對 /verify 自動重試
});
builder.Services.AddSingleton<ICaptchaVerifyClient, CaptchaVerifyClient>();
```

#### 驗證客戶端實作（`CaptchaVerifyClient.cs`）
```csharp
using System.Net.Http.Json;
using System.Text.Json;

public interface ICaptchaVerifyClient
{
    Task<bool> VerifyAsync(string captchaId, string userInput, CancellationToken ct = default);
}

public sealed class CaptchaServiceUnavailableException(string message, Exception? inner = null)
    : Exception(message, inner);

public sealed class CaptchaVerifyClient(IHttpClientFactory httpClientFactory, IConfiguration configuration)
    : ICaptchaVerifyClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public async Task<bool> VerifyAsync(string captchaId, string userInput, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(captchaId) || string.IsNullOrWhiteSpace(userInput))
        {
            return false;
        }

        var apiKey = configuration["CaptchaService:ApiKey"]
            ?? throw new CaptchaServiceUnavailableException("CaptchaService:ApiKey 未設定");
        var appId = configuration["CaptchaService:AppId"] ?? "my-dotnet-app";
        var scene = configuration["CaptchaService:Scene"] ?? "login";

        var payload = new
        {
            header = new { },
            body = new
            {
                appId,
                scene,
                captchaId = captchaId.Trim().ToLowerInvariant(),
                userInput = userInput.Trim()
            }
        };

        try
        {
            var client = httpClientFactory.CreateClient("CaptchaService");
            using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/v1/challenges/verify")
            {
                Content = JsonContent.Create(payload, options: JsonOptions)
            };
            request.Headers.Add("X-Api-Key", apiKey);

            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new CaptchaServiceUnavailableException(
                    $"CaptchaService 回傳非成功狀態碼: {(int)response.StatusCode}");
            }

            var envelope = await response.Content.ReadFromJsonAsync<VerifyResponseEnvelope>(JsonOptions, ct);
            if (envelope?.Header is null || envelope.Body is null)
            {
                throw new CaptchaServiceUnavailableException("CaptchaService 回應格式異常");
            }

            if (envelope.Header.Code == "00-000" && envelope.Body.Verified)
            {
                return true;
            }

            if (envelope.Header.Code == "CAP-004" && !envelope.Body.Verified)
            {
                return false;
            }

            throw new CaptchaServiceUnavailableException($"非預期的回應碼: {envelope.Header.Code}");
        }
        catch (CaptchaServiceUnavailableException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Fail-Closed：連線異常、逾時或解析失敗時一律拒絕登入
            throw new CaptchaServiceUnavailableException("驗證碼服務暫時無法使用", ex);
        }
    }

    private sealed record VerifyResponseEnvelope(ResponseHeader? Header, VerifyBody? Body);
    private sealed record ResponseHeader(string Code, string Message, double ExecTime);
    private sealed record VerifyBody(bool Verified);
}
```

---

### 3. Java (Java 17+ / Spring Boot) — 後端內部驗證範例

以下範例使用 JDK 內建 `java.net.http.HttpClient` 與 Jackson（`ObjectMapper`），無需額外 HTTP 套件，並完整實作 3 秒逾時、常規失敗與 Fail-Closed 例外處理。

```java
package com.gd.sample.captcha;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.fasterxml.jackson.databind.ObjectMapper;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.Collections;
import java.util.Locale;
import java.util.Map;

public class CaptchaVerifyClient {

    private static final String INTERNAL_VERIFY_PATH = "/internal/v1/challenges/verify";
    private static final String CODE_SUCCESS = "00-000";
    private static final String CODE_VERIFICATION_FAILED = "CAP-004";

    private final HttpClient httpClient;
    private final ObjectMapper objectMapper;
    private final String internalBaseUrl;
    private final String apiKey;
    private final String appId;
    private final String scene;

    public CaptchaVerifyClient(
            String internalBaseUrl,
            String apiKey,
            String appId,
            String scene,
            ObjectMapper objectMapper) {
        this.internalBaseUrl = internalBaseUrl.replaceAll("/+$", "");
        this.apiKey = apiKey;
        this.appId = appId;
        this.scene = scene;
        this.objectMapper = objectMapper;
        // 逾時即 Fail-Closed，切勿對 /verify 設定自動重試（GETDEL 具非冪等性）
        this.httpClient = HttpClient.newBuilder()
                .connectTimeout(Duration.ofSeconds(3))
                .build();
    }

    /**
     * 呼叫 captchaservice 內部驗證端點進行一次性圖形驗證碼校驗。
     *
     * @return true 表示驗證通過；false 表示驗證碼錯誤、過期或已消耗
     * @throws CaptchaServiceUnavailableException 服務不可用、逾時或鑑權錯誤時拋出（呼叫端應採 Fail-Closed 拒絕流程）
     */
    public boolean verify(String captchaId, String userInput) {
        if (captchaId == null || captchaId.isBlank() || userInput == null || userInput.isBlank()) {
            return false;
        }

        try {
            VerifyRequestBody body = new VerifyRequestBody(
                    appId,
                    scene,
                    captchaId.trim().toLowerCase(Locale.ROOT),
                    userInput.trim()
            );
            RequestEnvelope<VerifyRequestBody> requestEnvelope =
                    new RequestEnvelope<>(Collections.emptyMap(), body);
            String jsonBody = objectMapper.writeValueAsString(requestEnvelope);

            HttpRequest request = HttpRequest.newBuilder()
                    .uri(URI.create(internalBaseUrl + INTERNAL_VERIFY_PATH))
                    .timeout(Duration.ofSeconds(3))
                    .header("Content-Type", "application/json")
                    .header("X-Api-Key", apiKey)
                    .POST(HttpRequest.BodyPublishers.ofString(jsonBody, StandardCharsets.UTF_8))
                    .build();

            HttpResponse<String> response = httpClient.send(
                    request,
                    HttpResponse.BodyHandlers.ofString(StandardCharsets.UTF_8)
            );

            if (response.statusCode() != 200) {
                throw new CaptchaServiceUnavailableException(
                        "CaptchaService returned non-200 status: " + response.statusCode());
            }

            VerifyResponseEnvelope envelope = objectMapper.readValue(
                    response.body(),
                    VerifyResponseEnvelope.class
            );

            if (envelope == null || envelope.header() == null || envelope.body() == null) {
                throw new CaptchaServiceUnavailableException("CaptchaService returned malformed response");
            }

            if (CODE_SUCCESS.equals(envelope.header().code()) && envelope.body().verified()) {
                return true;
            }

            if (CODE_VERIFICATION_FAILED.equals(envelope.header().code()) && !envelope.body().verified()) {
                return false;
            }

            throw new CaptchaServiceUnavailableException(
                    "Unexpected CaptchaService response code: " + envelope.header().code());
        } catch (CaptchaServiceUnavailableException ex) {
            throw ex;
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();
            throw new CaptchaServiceUnavailableException("CaptchaService verification interrupted", ex);
        } catch (Exception ex) {
            throw new CaptchaServiceUnavailableException("CaptchaService is temporarily unavailable", ex);
        }
    }

    public record RequestEnvelope<T>(Map<String, Object> header, T body) {}

    public record VerifyRequestBody(String appId, String scene, String captchaId, String userInput) {}

    @JsonIgnoreProperties(ignoreUnknown = true)
    public record VerifyResponseEnvelope(ResponseHeader header, VerifyResponseBody body) {}

    @JsonIgnoreProperties(ignoreUnknown = true)
    public record ResponseHeader(String code, String message, double execTime) {}

    @JsonIgnoreProperties(ignoreUnknown = true)
    public record VerifyResponseBody(boolean verified) {}

    public static class CaptchaServiceUnavailableException extends RuntimeException {
        public CaptchaServiceUnavailableException(String message) {
            super(message);
        }

        public CaptchaServiceUnavailableException(String message, Throwable cause) {
            super(message, cause);
        }
    }
}
```

#### Controller 使用方式（Java）
```java
try {
    boolean passed = captchaVerifyClient.verify(form.getCaptchaId(), form.getCaptchaInput());
    if (!passed) {
        return ResponseEntity.badRequest().body("圖形驗證碼錯誤或已過期，請重新輸入！");
    }
} catch (CaptchaVerifyClient.CaptchaServiceUnavailableException ex) {
    // Fail-Closed：切勿在驗證碼服務故障時放行後續登入流程
    return ResponseEntity.status(503).body("驗證碼服務暫時無法使用，請稍後再試！");
}
// 驗證通過後再執行帳密驗證與發放 Session/Token
```

---

## 新系統接入與設定方式

若要讓新系統（例如 `portal`）接入 `captchaservice`，無需修改程式碼或資料庫，僅需於 `captchaservice/appsettings.json` 新增一筆 `Apps` 設定，並透過環境變數注入 `ApiKey`：

```json
{
  "CaptchaService": {
    "TrustedProxies": [ "172.31.254.10", "127.0.0.1" ],
    "RateLimit": {
      "WindowSeconds": 60,
      "IpLimitPerWindow": 30
    },
    "Apps": [
      {
        "AppId": "ssoproxy",
        "Enabled": true,
        "ApiKey": "",
        "DefaultScene": "login",
        "AllowedScenes": [ "login" ],
        "ChallengeType": "Alphanumeric",
        "CodeLength": 4,
        "ExpirySeconds": 180,
        "AppLimitPerWindow": 300,
        "AllowedOrigins": [ "http://test1.gd.com", "http://test2.gd.com" ]
      },
      {
        "AppId": "portal",
        "Enabled": true,
        "ApiKey": "",
        "DefaultScene": "login",
        "AllowedScenes": [ "login", "reset-password" ],
        "ChallengeType": "Math",
        "CodeLength": 4,
        "ExpirySeconds": 180,
        "AppLimitPerWindow": 200,
        "AllowedOrigins": [ "https://portal.gd.com" ]
      }
    ]
  }
}
```

並在 `docker-compose.yml`（或部署環境變數）中注入對應金鑰（切勿將真實金鑰提交至版控）：

```bash
CaptchaService__Apps__0__ApiKey=${CAPTCHA_SSOPROXY_API_KEY}
CaptchaService__Apps__1__ApiKey=${CAPTCHA_PORTAL_API_KEY}
```

---

## 本機啟動與測試

### 透過 Docker Compose 啟動完整 PoC 堆疊
1. 確認根目錄 `.env` 已設定 `CAPTCHA_SSOPROXY_API_KEY`（可用 `openssl rand -hex 32` 產生，參考 [../.env.example](../.env.example)）。
2. 啟動服務：
   ```bash
   docker-compose up --build -d
   docker-compose ps
   ```

### 執行單元測試
```bash
# 本機已安裝 .NET 10 SDK
dotnet test captchaservice.Tests/captchaservice.Tests.csproj

# 或透過 Docker SDK 容器執行
docker run --rm -v "$(pwd):/src" -w /src mcr.microsoft.com/dotnet/sdk:10.0-alpine \
  dotnet test captchaservice.Tests/captchaservice.Tests.csproj
```

---

## 資安與整合注意事項

1. **禁止對外暴露內部端點**：外部閘道（Nginx / F5）必須明確阻斷 `/captcha/internal/*` 與 `/captcha/health`，僅開放 `POST /captcha/api/v1/challenges`。
2. **嚴禁對 `/verify` 設定自動重試**：由於後端採用原子 `GETDEL`，若請求已到達伺服器並消耗驗證碼但網路逾時，自動重試會必然失敗；請設定短逾時（建議 3 秒）並直接提示使用者重試。
3. **強制 Fail-Closed**：當驗證碼服務不可達、逾時或回傳 `503` 時，接入系統必須拒絕登入或敏感操作，禁止自動放行。
4. **敏感資訊遮罩**：所有呼叫端日誌**嚴禁**記錄 `X-Api-Key` 明文與使用者輸入的驗證碼內容。
5. **跨系統／跨情境不可混用**：產生與驗證時傳入的 `appId` 與 `scene` 必須完全一致，且 `X-Api-Key` 必須隸屬於同一個 `appId`。

---

## 關聯文件

- 功能需求文件 (PRD)：[../docs/requirements/captcha-service.md](../docs/requirements/captcha-service.md)
- 系統分析文件 (SA)：[../docs/sa/captcha-service-sa.md](../docs/sa/captcha-service-sa.md)
- 系統設計文件 (SD)：[../docs/sd/captcha-service-sd.md](../docs/sd/captcha-service-sd.md)
- 測試計畫與測試案例：[../docs/testing/captcha-service-test-cases.md](../docs/testing/captcha-service-test-cases.md)
