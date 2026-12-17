using System.Net;
using System.Security.Cryptography.X509Certificates;
using gd.Extensions;
using gd.Util;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using NLog;
using NLog.Common;
using NLog.Web;
using ssoproxy.Middleware;
using ssoproxy.Proxy;
using ssoproxy.Repository;
using ssoproxy.Repository.Proxy;
using ssoproxy.Services.Auth;
using ssoproxy.Services.Proxy;
using Yarp.ReverseProxy.Configuration;

var containerName = Environment.GetEnvironmentVariable("SSOPROXY_CONTAINER_NAME");
if (Util.IsEmpty(containerName))
{
    containerName = "local";
}

var internalLogDir = ResolveWritableLogDirectory();
InternalLogger.LogFile = Path.Combine(internalLogDir, $"{containerName}-internal-nlog.{DateTimeUtil.FormatDateTime(DateTime.Now, "yyyyMMdd")}.log");

static string ResolveWritableLogDirectory()
{
    var candidates = new[]
    {
        "/app/logs",
        Path.Combine(AppContext.BaseDirectory, "logs"),
        Path.Combine(Path.GetTempPath(), "ssoproxy-logs")
    };

    foreach (var candidate in candidates)
    {
        try
        {
            if (candidate == "/app/logs" && !Directory.Exists(candidate))
            {
                continue;
            }

            Directory.CreateDirectory(candidate);
            var probeFile = Path.Combine(candidate, $".write-probe-{Guid.NewGuid():N}");
            using (File.Create(probeFile))
            {
            }

            File.Delete(probeFile);
            return candidate;
        }
        catch
        {
            // 目錄不可寫入時退回下一個候選路徑
        }
    }

    return Path.GetTempPath();
}

var logger = LogManager.Setup().LoadConfigurationFromFile("nlog.config").GetCurrentClassLogger();
try
{
    logger.Info("******* Application starting *******");

    var builder = WebApplication.CreateBuilder(args);

    // 關閉 Kestrel Server 標頭，避免洩露伺服器版本指紋
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.AddServerHeader = false;
    });

    // 配置結構化 JSON Log
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(options =>
    {
        options.IncludeScopes = true;
        options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
    });

    // 啟用 NLog 作為 host 日誌提供者
    builder.Host.UseNLog();

    // Add services to the container.
    builder.Services.AddControllersWithViews();
    builder.Services.AddAntiforgery(options =>
    {
        options.Cookie.Name = "sso_antiforgery";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.HeaderName = "X-CSRF-TOKEN";
        // 由 SecurityHeadersMiddleware 統一輸出 X-Frame-Options: DENY，避免 Antiforgery 預設寫入 SAMEORIGIN
        options.SuppressXFrameOptionsHeader = true;

        var requireSecureCookie = builder.Configuration.GetValue<bool?>("Security:RequireSecureCookie");
        options.Cookie.SecurePolicy = requireSecureCookie switch
        {
            true => CookieSecurePolicy.Always,
            false => CookieSecurePolicy.SameAsRequest,
            null => builder.Environment.IsDevelopment()
                ? CookieSecurePolicy.SameAsRequest
                : CookieSecurePolicy.Always
        };
    });

    // 配置 Data Protection 金鑰存放與選擇性憑證靜態加密
    var configuredKeyDir = builder.Configuration["DataProtection:KeyDirectory"];
    var dataProtectionKeyDir = !Util.IsEmpty(configuredKeyDir)
        ? configuredKeyDir!
        : Directory.Exists("/app/dp-keys")
            ? "/app/dp-keys"
            : Path.Combine(AppContext.BaseDirectory, "dp-keys");
    Directory.CreateDirectory(dataProtectionKeyDir);

    var dataProtectionBuilder = builder.Services
        .AddDataProtection()
        .SetApplicationName("ssoproxy")
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeyDir));

    var dpCertPath = builder.Configuration["DataProtection:CertificatePath"];
    if (!Util.IsEmpty(dpCertPath))
    {
        var dpCertPassword = builder.Configuration["DataProtection:CertificatePassword"];
        var dpCert = X509CertificateLoader.LoadPkcs12FromFile(dpCertPath!, dpCertPassword);
        dataProtectionBuilder.ProtectKeysWithCertificate(dpCert);
    }

    // 配置反向代理 ForwardedHeaders（僅信任設定檔中明確列舉之代理主機，以正確辨識 X-Forwarded-Proto）
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        var trustedProxies = builder.Configuration.GetSection("Security:TrustedProxies").Get<string[]>() ?? Array.Empty<string>();
        foreach (var proxyIp in trustedProxies)
        {
            if (IPAddress.TryParse(proxyIp, out var parsedIp))
            {
                options.KnownProxies.Add(parsedIp);
            }
        }
    });

    // 配置 HSTS（正式環境或啟用 HTTPS 強制模式時套用）
    builder.Services.AddHsts(options =>
    {
        options.MaxAge = TimeSpan.FromDays(365);
        options.IncludeSubDomains = true;
        options.Preload = true;
    });

    // 註冊 HttpClient factory，供其他需要注入 HttpClient 的服務使用
    builder.Services.AddHttpClient();
    builder.Services.AddHttpClient(CaptchaServiceProxy.HttpClientName, client =>
    {
        var timeoutSeconds = Math.Clamp(
            builder.Configuration.GetValue<int?>("CaptchaService:TimeoutSeconds") ?? 3,
            1,
            30);
        client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
    });

    // 2. 一行程式碼動態掃描並註冊該命名空間下所有的 Service 類別
    var namespacesToScan = new[] { "ssoproxy.Services", "ssoproxy.Proxy", "ssoproxy.Repository" }; // 這裡可以加入更多命名空間
    builder.Services.AddNamespaceComponents(namespacesToScan, ServiceLifetime.Singleton);

    // 註冊 health check endpoint
    builder.Services.AddHealthChecks();

    // 3. 註冊 Redis 連線 (可依實際需求調整)
    var redisConnectionString = builder.Configuration.GetConnectionString("Redis");

    // 將 IConnectionMultiplexer 注入到 DI，供 RedisDatabase 與其他需要的服務使用
    builder.Services.AddSingleton<StackExchange.Redis.IConnectionMultiplexer>(sp =>
    {
        return ssoproxy.Repository.Redis.RedisConnector.Connect(redisConnectionString);
    });
    builder.Services.AddSingleton<ssoproxy.Repository.Redis.IRedisDatabase, ssoproxy.Repository.Redis.RedisDatabase>();

    // 4. 註冊資料庫與服務元件
    builder.Services.AddSingleton<SqlConnectionFactory>();
    builder.Services.AddSingleton<IReverseProxyConfigDao, ReverseProxyConfigDao>();
    builder.Services.AddSingleton<ssoproxy.Services.Auth.IPathValidatorService, ssoproxy.Services.Auth.PathValidatorService>();
    builder.Services.AddSingleton<ssoproxy.Services.Auth.IRouteAuthPolicyService, ssoproxy.Services.Auth.RouteAuthPolicyService>();
    builder.Services.AddSingleton<ssoproxy.Services.Auth.ILoginService, ssoproxy.Services.Auth.LoginService>();
    builder.Services.AddSingleton<ssoproxy.Services.Auth.ITokenService, ssoproxy.Services.Auth.TokenService>();
    builder.Services.AddSingleton<ssoproxy.Services.Auth.ICaptchaService, ssoproxy.Services.Auth.CaptchaService>();

    // 5. 註冊 YARP 動態組態提供者與初始化服務（啟動後由 DB 載入並同步寫入 Redis）
    var dynamicProxyConfigProvider = new DynamicProxyConfigProvider();
    builder.Services.AddSingleton(dynamicProxyConfigProvider);
    builder.Services.AddSingleton<IProxyConfigProvider>(dynamicProxyConfigProvider);
    builder.Services.AddSingleton<IReverseProxyConfigService, ReverseProxyConfigService>();
    builder.Services.AddReverseProxy();

    var app = builder.Build();

    // Fail-Fast 啟動檢核：確認 Jwe:Secret 已正確配置且強度足夠（>= 256-bit），避免延遲到執行期才報錯
    _ = app.Services.GetRequiredService<ITokenService>();

    try
    {
        var reverseProxyConfigService = app.Services.GetRequiredService<IReverseProxyConfigService>();
        await reverseProxyConfigService.InitializeFromDatabaseAsync();
    }
    catch (Exception ex)
    {
        logger.Warn(ex, "Unable to initialize YARP reverse proxy config from DB or Redis at startup.");
    }

    logger.Info("Application startup");

    // 優先處理受信任反向代理轉傳的 X-Forwarded-Proto / X-Forwarded-For，使 Request.IsHttps 生效
    app.UseForwardedHeaders();

    // 統一補齊 HTTP 安全回應標頭並移除伺服器指紋
    app.UseMiddleware<SecurityHeadersMiddleware>();

    // 正式環境或顯式啟用時強制套用 HSTS 與 HTTPS 重導向
    var enableHttpsEnforcement = app.Configuration.GetValue<bool?>("Security:EnableHttpsEnforcement")
        ?? !app.Environment.IsDevelopment();
    if (enableHttpsEnforcement)
    {
        app.UseHsts();
        app.UseHttpsRedirection();
    }

    // 靜態檔案支援（須位於 UseRouting 之前，避免 YARP catch-all 路由先命中導致本機 CSS/JS 被轉發至後端）
    app.UseStaticFiles();

    // 顯式啟用路由匹配，確保 StaticFiles 先行處理本機靜態資源
    app.UseRouting();

    // 6. 建立統一安全過濾器，先攔截可疑的 URL / Header / Query / Form 輸入，再執行身份驗證
    app.UseMiddleware<SecurityFilterMiddleware>();

    // 7. 全局防禦 Middleware (包含由 IPathValidatorService 處理的免檢驗過濾，以及 Token 驗證)
    app.UseMiddleware<GlobalDefenseMiddleware>();

    // 設定 MVC 預設路由，優先處理登入頁等本機 Controller 路由
    app.MapControllerRoute(
        name: "default",
        pattern: "Home/{action=Index}/{id?}");

    // 設定 YARP Reverse Proxy 路由 (再處理 host-based 轉發)
    app.MapReverseProxy();

    // 7. 註冊health check endpoint
    app.MapHealthChecks("/health").AllowAnonymous();

    app.Run();
}
catch (Exception ex)
{
    logger.Error(ex, "Application terminated unexpectedly");
    throw;
}
finally
{
    logger.Info("******* Application shutting down *******");
    LogManager.Shutdown();
}
