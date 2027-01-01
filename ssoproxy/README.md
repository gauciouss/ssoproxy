# SSO Proxy 服務說明與串接指南

**Webview 邊緣防禦與單一登入代理系統（SSO Proxy）**採「強大邊緣、後端放手」架構，在網路邊界統一接管安全過濾（SQL Injection / XSS）、SSO 登入與雙憑證續期、憑證隔離及 YARP 動態路由轉發。下游網站與業務 API **無須自行實作登入或 JWE 解密**，只需信任來自內網 `ssoproxy` 注入的 `X-User-Info` 標頭即可。

> **文件拆分說明**：原本檔內之完整系統設計文件（v2.3.0）已依專案 `doc-driven-dev` 規範拆分為獨立的 **SA** 與 **SD** 文件存放於 [docs/](../docs/) 目錄；本檔改作為文件入口、快速啟動、串接指南與多語言 Sample Code。

---

## 1. 相關文件連結

| 文件類型 | 連結 | 內容摘要 |
| :--- | :--- | :--- |
| **核心系統分析（SA）** | [docs/sa/ssoproxy-core-sa.md](../docs/sa/ssoproxy-core-sa.md) | 系統概述、設計哲學、拓撲邊界、使用案例（`UC-01`~`UC-05`）、驗證分流表、商業規則（`BR-01`~`BR-07`）與安全矩陣 |
| **核心系統設計（SD）** | [docs/sd/ssoproxy-core-sd.md](../docs/sd/ssoproxy-core-sd.md) | 技術堆疊、管線順序、元件對照、標頭改寫契約、時序圖、錯誤碼、Docker 拓撲與完整 `appsettings.json` 參數規格 |
| **文件總索引** | [docs/README.md](../docs/README.md) | 專案所有需求、SA、SD、測試與 ADR 文件總表 |
| **全系統架構規範** | [DESIGN.md](../DESIGN.md) / [CODING_GUIDELINE.md](../CODING_GUIDELINE.md) | 分層邊界、例外規範、Redis Key 命名與日誌規範 |
| **專題：Token 管理** | [SA](../docs/sa/token-management-sa.md) / [SD](../docs/sd/token-management-sd.md) / [測試](../docs/testing/token-management-test-cases.md) | 線上 Token 索引、查詢與單筆／全帳號強制撤銷 |
| **專題：圖形驗證碼** | [SA](../docs/sa/captcha-service-sa.md) / [SD](../docs/sd/captcha-service-sd.md) / [測試](../docs/testing/captcha-service-test-cases.md) | 獨立 `captchaservice` 產生、S2S 核銷與雙層限流 |
| **專題：Refresh Token** | [SA](../docs/sa/refresh-token-sa.md) / [SD](../docs/sd/refresh-token-sd.md) / [測試](../docs/testing/refresh-token-test-cases.md) | 雙憑證輪換、10s 寬限期、Reuse Detection 與 3B 無感續期 |
| **測試與部署** | [E2E Playwright](../docs/testing/e2e-playwright-test-cases.md) / [壓力測試計劃](../docs/testing/stress-test-plan.md) / [正式部署規劃](../docs/deployment/production-deployment-plan.md) | 自動化驗收、效能壓測與 Air-gapped F5 部署指南 |

---

## 2. 本機快速啟動與驗證

```bash
# 啟動完整 PoC 堆疊
docker compose up -d --build
docker compose ps
docker compose logs -f sso-poc-proxy1
```

若要使用 Host-based YARP 路由，請於本機 `/etc/hosts` 加入：

```text
127.0.0.1 test1.gd.com test2.gd.com test3.gd.com
```

取得雙憑證並驗證轉發：

```bash
# 1. API 登入簽發雙憑證
curl -X POST http://test1.gd.com/api/auth/token \
  -H 'Content-Type: application/json' \
  -d '{"username":"Y789000130","password":"0000"}'

# 2. 攜帶 Cookie 存取受保護網頁
curl -H 'Host: test1.gd.com' --cookie 'sso_token=<access_token>' http://127.0.0.1/

# 3. 攜帶 Bearer 呼叫 /api/auth/Me
curl -H 'Authorization: Bearer <access_token>' http://test1.gd.com/api/auth/Me
```

---

## 3. 受保護系統串接指南

### 3.1 四步驟串接流程

1. **網路邊界隔離（必做）**：下游應用（Java / .NET / Node.js / SPA Server）僅開放內網接收來自 `ssoproxy` 的連線，**不可直接對外暴露並無條件信任外部傳入的 `X-User-Info`**。建議在下游 Filter / Middleware 中再多加一層信任代理 IP（或網段 CIDR）檢核。
2. **註冊 YARP 動態路由**：於管理後台 `ssoproxymgr` 設定 `match_hosts`、`match_path`、`route_order`、`require_token`（預設 `true` 全保護）與 `bypass_path_patterns`（選填，每行一筆 Regex），並呼叫 `POST /api/Mgr/publish` 熱更新生效。
3. **後端直接讀取 `X-User-Info`**：通過驗證的請求轉發下游前，`ssoproxy` 會**移除 `Authorization` 標頭**、**剝離 `sso_refresh_token` Cookie**，並**新增／覆寫 `X-User-Info` 標頭**。後端統一解析此標頭取得身分，不需持有 JWE 金鑰或連入 Redis。
   * 注意：命中免驗證白名單或 `require_token = false` 的公開路徑**不會**注入 `X-User-Info`（且會主動清除外部偽造值）。
4. **前端 / 用戶端處理憑證生命週期**：依下列回應狀態與錯誤碼決定刷新或重登。

### 3.2 `X-User-Info` 標頭格式範例

以下為目前 [LoginService.cs](Services/Auth/LoginService.cs) 注入至 `X-User-Info` 的 JSON Payload 範例（頂層為陣列）：

```json
[
  {
    "ID": "Y789000130",
    "Accounts": {
      "STK": [{ "acno": "7000307", "bhno": "9228", "name": "STK帳號" }],
      "OSB": [{ "acno": "20009103003", "bhno": "9228", "name": "OSB帳號" }]
    }
  }
]
```

### 3.3 端點與錯誤碼速查表

| 端點 / 錯誤碼 | HTTP | 用戶端應採取之動作 |
| :--- | :--- | :--- |
| `POST /api/auth/token` | `200` | Native App / API 登入，取得 `body.token` 與 `body.refreshToken` |
| `GET /api/auth/Me` | `200` | 取得目前登入者資訊（支援同源 Cookie 或 `Authorization: Bearer`） |
| `POST /api/auth/refresh` | `200` | 換發新雙憑證。**Cookie 模式**：不帶 JSON Body（須同源通過 CSRF）；**Bearer 模式**：傳入 `{ "refreshToken": "..." }` |
| `POST /api/auth/logout` | `200` | 撤銷該筆工作階段所屬整條 `familyId` 並清除雙 Cookie |
| `header.code = "00-000"` | `200` | 成功 |
| `header.code = "SSO-003"` | `401` | **Access Token 已過期**：呼叫 `POST /api/auth/refresh` 換發後自動重試原請求 |
| `header.code = "SSO-001"` | `401` | Token 無效、竄改或已撤銷：導向 `/Home/SsoLogin?returnUrl=...` 重新登入 |
| `header.code = "99-003"` | `401` | 缺少憑證：導向 `/Home/SsoLogin?returnUrl=...` 重新登入 |
| `header.code = "99-005"` | `403` | Cookie 模式跨站 CSRF 被阻斷：確認 `Origin` / `Referer` 與 `Host` 同源 |

> 完整契約與 3B 整頁無感續期規則請參閱 [docs/sd/ssoproxy-core-sd.md](../docs/sd/ssoproxy-core-sd.md)。

---

## 4. 串接 Sample Code

### 4.1 Java（Spring Boot 3 / Servlet）後端串接

適用於掛載於 `ssoproxy` 後方的 Java 業務服務。範例以 `OncePerRequestFilter` 檢核來源是否為受信任的 `ssoproxy` IP，再解析 `X-User-Info` 存入 Request Attribute 供 Controller 使用。

**1. 使用者模型 `SsoUserProfile.java`**

```java
package com.example.sso;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.fasterxml.jackson.annotation.JsonProperty;
import java.util.List;

@JsonIgnoreProperties(ignoreUnknown = true)
public record SsoUserProfile(
    @JsonProperty("ID") String id,
    @JsonProperty("Accounts") Accounts accounts
) {
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Accounts(
        @JsonProperty("STK") List<AccountItem> stk,
        @JsonProperty("OSB") List<AccountItem> osb
    ) {}

    @JsonIgnoreProperties(ignoreUnknown = true)
    public record AccountItem(
        String acno,
        String bhno,
        String name
    ) {}
}
```

**2. 驗證標頭過濾器 `SsoUserContextFilter.java`**

```java
package com.example.sso;

import com.fasterxml.jackson.core.type.TypeReference;
import com.fasterxml.jackson.databind.ObjectMapper;
import jakarta.servlet.FilterChain;
import jakarta.servlet.ServletException;
import jakarta.servlet.http.HttpServletRequest;
import jakarta.servlet.http.HttpServletResponse;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Component;
import org.springframework.web.filter.OncePerRequestFilter;

import java.io.IOException;
import java.util.List;
import java.util.Set;

@Component
public class SsoUserContextFilter extends OncePerRequestFilter {

    public static final String USER_ATTR = "SSO_USER_PROFILE";
    private static final String HEADER_USER_INFO = "X-User-Info";
    private static final Set<String> PUBLIC_PATHS = Set.of("/health", "/public/");

    private final ObjectMapper objectMapper;
    private final Set<String> trustedProxyIps;

    public SsoUserContextFilter(
            ObjectMapper objectMapper,
            @Value("${sso.trusted-proxy-ips:172.31.254.11,172.31.254.12,127.0.0.1}") Set<String> trustedProxyIps) {
        this.objectMapper = objectMapper;
        this.trustedProxyIps = trustedProxyIps;
    }

    @Override
    protected void doFilterInternal(
            HttpServletRequest request,
            HttpServletResponse response,
            FilterChain filterChain) throws ServletException, IOException {

        String path = request.getRequestURI();
        if (PUBLIC_PATHS.stream().anyMatch(path::startsWith)) {
            filterChain.doFilter(request, response);
            return;
        }

        // 防偽造：僅採信來自受信任 ssoproxy 節點的 X-User-Info
        String remoteAddr = request.getRemoteAddr();
        if (!trustedProxyIps.contains(remoteAddr)) {
            response.sendError(HttpStatus.FORBIDDEN.value(), "Untrusted proxy source");
            return;
        }

        String rawUserInfo = request.getHeader(HEADER_USER_INFO);
        if (rawUserInfo == null || rawUserInfo.isBlank()) {
            response.sendError(HttpStatus.UNAUTHORIZED.value(), "Missing X-User-Info header");
            return;
        }

        try {
            List<SsoUserProfile> profiles = objectMapper.readValue(
                    rawUserInfo, new TypeReference<>() {});
            if (profiles.isEmpty() || profiles.get(0).id() == null) {
                response.sendError(HttpStatus.UNAUTHORIZED.value(), "Invalid X-User-Info payload");
                return;
            }
            request.setAttribute(USER_ATTR, profiles.get(0));
            filterChain.doFilter(request, response);
        } catch (Exception ex) {
            response.sendError(HttpStatus.BAD_REQUEST.value(), "Malformed X-User-Info header");
        }
    }
}
```

**3. 業務 Controller `OrderController.java`**

```java
package com.example.sso;

import jakarta.servlet.http.HttpServletRequest;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

import java.util.Map;

@RestController
@RequestMapping("/api/orders")
public class OrderController {

    @GetMapping
    public Map<String, Object> listOrders(HttpServletRequest request) {
        SsoUserProfile user = (SsoUserProfile) request.getAttribute(SsoUserContextFilter.USER_ATTR);
        return Map.of(
            "userId", user.id(),
            "stkAccounts", user.accounts() != null ? user.accounts().stk() : java.util.List.of(),
            "orders", java.util.List.of()
        );
    }
}
```

> 若下游服務經由 K8s Ingress 或多段內網 NAT 轉發，請將 `trustedProxyIps` 調整為實際 CIDR 網段比對邏輯（例如 Spring Security `IpAddressMatcher`）。

---

### 4.2 .NET（ASP.NET Core 8 / 10）後端串接

適用於掛載於 `ssoproxy` 後方的 ASP.NET Core Web API 或 MVC 服務。透過自訂 `AuthenticationHandler` 解析 `X-User-Info` 轉為標準 `ClaimsPrincipal`，即可無縫搭配 `[Authorize]` 與 `User`。

**1. 使用者模型 `SsoUserModels.cs`**

```csharp
namespace MyBackend.Auth;

public sealed record SsoUserProfile(string Id, SsoAccounts? Accounts);

public sealed record SsoAccounts(
    IReadOnlyList<SsoAccountItem>? Stk,
    IReadOnlyList<SsoAccountItem>? Osb);

public sealed record SsoAccountItem(string Acno, string Bhno, string Name);
```

**2. 自訂驗證 Handler `SsoProxyAuthenticationHandler.cs`**

```csharp
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace MyBackend.Auth;

public sealed class SsoProxyAuthOptions : AuthenticationSchemeOptions
{
    public string HeaderName { get; set; } = "X-User-Info";
    public string[] TrustedProxyIps { get; set; } = ["172.31.254.11", "172.31.254.12", "127.0.0.1"];
}

public sealed class SsoProxyAuthenticationHandler(
    IOptionsMonitor<SsoProxyAuthOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<SsoProxyAuthOptions>(options, logger, encoder)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // 防偽造：僅採信受信任 ssoproxy 節點來源 IP
        var remoteIp = Context.Connection.RemoteIpAddress;
        var isTrusted = remoteIp is not null && Options.TrustedProxyIps.Any(allowed =>
            IPAddress.TryParse(allowed, out var parsed) &&
            (parsed.Equals(remoteIp) || (remoteIp.IsIPv4MappedToIPv6 && parsed.Equals(remoteIp.MapToIPv4()))));

        if (!isTrusted)
        {
            return Task.FromResult(AuthenticateResult.Fail("Untrusted proxy source."));
        }

        if (!Request.Headers.TryGetValue(Options.HeaderName, out var headerValues))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var rawJson = headerValues.ToString();
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        try
        {
            var profiles = JsonSerializer.Deserialize<List<SsoUserProfile>>(rawJson, JsonOptions);
            var user = profiles?.FirstOrDefault();
            if (user is null || string.IsNullOrWhiteSpace(user.Id))
            {
                return Task.FromResult(AuthenticateResult.Fail("Invalid X-User-Info payload."));
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, user.Id),
                new("sso:user_json", rawJson)
            };

            if (user.Accounts?.Stk is { Count: > 0 } stkAccounts)
            {
                foreach (var acc in stkAccounts)
                {
                    claims.Add(new Claim("sso:stk_account", $"{acc.Bhno}-{acc.Acno}"));
                }
            }

            var identity = new ClaimsIdentity(claims, Scheme.Name);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, Scheme.Name);

            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
        catch (JsonException ex)
        {
            Logger.LogWarning(ex, "Failed to deserialize {HeaderName}.", Options.HeaderName);
            return Task.FromResult(AuthenticateResult.Fail("Malformed X-User-Info header."));
        }
    }
}
```

**3. `Program.cs` 註冊與 `OrderController.cs`**

```csharp
// Program.cs
using Microsoft.AspNetCore.Authorization;
using MyBackend.Auth;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddAuthentication("SsoProxy")
    .AddScheme<SsoProxyAuthOptions, SsoProxyAuthenticationHandler>("SsoProxy", options =>
    {
        options.TrustedProxyIps = builder.Configuration
            .GetSection("Sso:TrustedProxyIps").Get<string[]>()
            ?? ["172.31.254.11", "172.31.254.12", "127.0.0.1"];
    });

builder.Services.AddAuthorization();
builder.Services.AddControllers();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();
```

```csharp
// OrderController.cs
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MyBackend.Controllers;

[ApiController]
[Route("api/orders")]
[Authorize]
public sealed class OrderController : ControllerBase
{
    [HttpGet]
    public IActionResult ListOrders()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var stkAccounts = User.FindAll("sso:stk_account").Select(c => c.Value).ToList();
        return Ok(new { userId, stkAccounts, orders = Array.Empty<object>() });
    }
}
```

---

### 4.3 Client-Server 分離式架構（SPA 前端 + 獨立後端 API）

建議將 SPA 前端與獨立後端 API 掛載在**同一對外網域**下（由 `ssoproxy` 的 YARP 依 Path 分流），如此瀏覽器端可直接享受 `HttpOnly` Cookie 安全、免跨網域 CORS 設定，且不會暴露 `sso_refresh_token` 給前端 JS 或後端 API。

```mermaid
flowchart LR
    SPA["Browser SPA<br/>(同源 Cookie: sso_token)"] --> Proxy["ssoproxy (https://app.company.com)<br/>YARP Path 路由"]
    Proxy -->|"GET / (整頁導覽支援 3B 續期)"| Static["SPA 靜態主機 / SSR"]
    Proxy -->|"/api/auth/*"| AuthLocal["ssoproxy 本機 AuthController"]
    Proxy -->|"/api/orders/* (注入 X-User-Info)"| ApiServer["獨立後端 API Server<br/>(Node.js / Java / .NET)"]
```

#### 4.3.1 前端 Client（TypeScript `ssoFetch.ts` — Cookie 同源模式 + Single-Flight 併發刷新鎖）

```ts
// src/lib/ssoFetch.ts
export interface SsoResponseEntity<T = unknown> {
  header?: {
    code?: string;
    Code?: string;
    message?: string;
    Message?: string;
  };
  body?: T | null;
}

function getHeaderCode(entity: SsoResponseEntity | null): string {
  return entity?.header?.code ?? entity?.header?.Code ?? '';
}

function redirectToSsoLogin(): never {
  const returnUrl = window.location.pathname + window.location.search;
  window.location.assign(`/Home/SsoLogin?returnUrl=${encodeURIComponent(returnUrl)}`);
  throw new Error('Redirecting to SSO login');
}

// Single-Flight 鎖：多個併發 API 同時收到 401 + SSO-003 時，僅送出一次 refresh
let refreshPromise: Promise<boolean> | null = null;

async function refreshCookieSession(): Promise<boolean> {
  if (!refreshPromise) {
    refreshPromise = (async () => {
      try {
        // Cookie 模式：不帶 JSON Body，須同源以通過 CSRF 驗證
        const res = await fetch('/api/auth/refresh', {
          method: 'POST',
          credentials: 'same-origin',
          headers: { 'X-Requested-With': 'XMLHttpRequest' },
        });
        if (!res.ok) return false;
        const data = (await res.json()) as SsoResponseEntity;
        return getHeaderCode(data) === '00-000';
      } catch {
        return false;
      } finally {
        refreshPromise = null;
      }
    })();
  }
  return refreshPromise;
}

export async function ssoFetch(input: RequestInfo | URL, init: RequestInit = {}): Promise<Response> {
  const headers = new Headers(init.headers);
  if (!headers.has('X-Requested-With')) {
    headers.set('X-Requested-With', 'XMLHttpRequest');
  }

  const doRequest = () =>
    fetch(input, {
      ...init,
      headers,
      credentials: 'same-origin',
    });

  const response = await doRequest();
  if (response.status !== 401) {
    return response;
  }

  let entity: SsoResponseEntity | null = null;
  try {
    entity = (await response.clone().json()) as SsoResponseEntity;
  } catch {
    entity = null;
  }

  const code = getHeaderCode(entity);
  if (code === 'SSO-003') {
    const refreshed = await refreshCookieSession();
    if (refreshed) {
      return doRequest(); // 刷新成功後以新 Cookie 重試一次
    }
    redirectToSsoLogin();
  }

  // SSO-001（無效/已撤銷）或 99-003（缺憑證）一律重導登入頁
  if (code === 'SSO-001' || code === '99-003') {
    redirectToSsoLogin();
  }

  return response;
}

export async function fetchCurrentUser<T = unknown>(): Promise<T | null> {
  const res = await ssoFetch('/api/auth/Me');
  if (!res.ok) return null;
  const entity = (await res.json()) as SsoResponseEntity<T>;
  return getHeaderCode(entity) === '00-000' ? (entity.body ?? null) : null;
}

export async function logout(): Promise<void> {
  await fetch('/api/auth/logout', {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'X-Requested-With': 'XMLHttpRequest' },
  });
  redirectToSsoLogin();
}
```

> 若前端使用 SSR 框架（如 Nuxt 3），請參考實作範例 [target-web3/app/composables/useSsoAuth.ts](../target-web3/app/composables/useSsoAuth.ts)。純靜態頁同源串接可參考 [target-web1/index.html](../target-web1/index.html)。

#### 4.3.2 獨立後端 API Server（Node.js / Express + TypeScript）

```ts
// src/middleware/ssoUser.ts
import type { Request, Response, NextFunction } from 'express';

export interface SsoUserProfile {
  ID: string;
  Accounts?: {
    STK?: Array<{ acno: string; bhno: string; name: string }>;
    OSB?: Array<{ acno: string; bhno: string; name: string }>;
  };
}

declare global {
  namespace Express {
    interface Request {
      ssoUser?: SsoUserProfile;
    }
  }
}

const TRUSTED_PROXY_IPS = new Set(
  (process.env.TRUSTED_PROXY_IPS ?? '172.31.254.11,172.31.254.12,127.0.0.1,::1')
    .split(',')
    .map((ip) => ip.trim())
    .filter(Boolean)
);

function normalizeIp(ip?: string): string {
  if (!ip) return '';
  return ip.startsWith('::ffff:') ? ip.slice(7) : ip;
}

export function requireSsoUser(req: Request, res: Response, next: NextFunction): void {
  const remoteIp = normalizeIp(req.socket.remoteAddress);
  if (!TRUSTED_PROXY_IPS.has(remoteIp)) {
    res.status(403).json({ message: 'Untrusted proxy source' });
    return;
  }

  const rawHeader = req.headers['x-user-info'];
  const rawJson = Array.isArray(rawHeader) ? rawHeader[0] : rawHeader;
  if (!rawJson) {
    res.status(401).json({ message: 'Missing X-User-Info header' });
    return;
  }

  try {
    const profiles = JSON.parse(rawJson) as SsoUserProfile[];
    const user = profiles[0];
    if (!user?.ID) {
      res.status(401).json({ message: 'Invalid X-User-Info payload' });
      return;
    }
    req.ssoUser = user;
    next();
  } catch {
    res.status(400).json({ message: 'Malformed X-User-Info header' });
  }
}

// src/app.ts
// import express from 'express';
// const app = express();
// app.get('/api/orders', requireSsoUser, (req, res) => {
//   res.json({ userId: req.ssoUser!.ID, accounts: req.ssoUser!.Accounts ?? {}, orders: [] });
// });
```

#### 4.3.3 補充對照：Native App / 純 Bearer 分離式用戶端

若用戶端為無 Cookie 環境（iOS / Android / Desktop / 獨立 CLI），改走 `Authorization: Bearer` 並在收到 `401 + SSO-003` 時以 JSON Body 呼叫 `/api/auth/refresh`：

```ts
// src/lib/ssoBearerClient.ts
const SSO_BASE_URL = 'https://app.company.com';

let accessToken = '';
let refreshToken = '';

export async function login(username: string, password: string): Promise<void> {
  const res = await fetch(`${SSO_BASE_URL}/api/auth/token`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ username, password }),
  });
  const entity = await res.json();
  const code = entity?.header?.code ?? entity?.header?.Code;
  if (!res.ok || code !== '00-000') {
    throw new Error(entity?.header?.message ?? 'Login failed');
  }
  accessToken = entity.body.token;
  refreshToken = entity.body.refreshToken;
}

async function refreshBearer(): Promise<boolean> {
  const res = await fetch(`${SSO_BASE_URL}/api/auth/refresh`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ refreshToken }),
  });
  if (!res.ok) return false;
  const entity = await res.json();
  const code = entity?.header?.code ?? entity?.header?.Code;
  if (code !== '00-000') return false;
  accessToken = entity.body.token;
  refreshToken = entity.body.refreshToken;
  return true;
}

export async function callApi(path: string, init: RequestInit = {}): Promise<Response> {
  const send = () => {
    const headers = new Headers(init.headers);
    headers.set('Authorization', `Bearer ${accessToken}`);
    return fetch(`${SSO_BASE_URL}${path}`, { ...init, headers });
  };

  const res = await send();
  if (res.status !== 401) return res;

  const entity = await res.clone().json().catch(() => null);
  const code = entity?.header?.code ?? entity?.header?.Code;
  if (code === 'SSO-003' && (await refreshBearer())) {
    return send();
  }
  throw new Error(`Authentication required (code=${code ?? 'unknown'})`);
}
```
