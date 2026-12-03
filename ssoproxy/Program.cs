using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using gd.Core;
using gd.Extensions;
using gd.Util;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using NLog;
using NLog.Common;
using NLog.Web;
using ssoproxy.Core;
using ssoproxy.Middleware;
using ssoproxy.Proxy;
using ssoproxy.Repository;
using ssoproxy.Repository.Proxy;
using ssoproxy.Services.Auth;
using ssoproxy.Services.Proxy;
using Yarp.ReverseProxy.Configuration;
using ssoproxy.Models;

var containerName = Environment.GetEnvironmentVariable("SSOPROXY_CONTAINER_NAME");
if (Util.IsEmpty(containerName))
{
    containerName = "local";
}

var internalLogDir = Directory.Exists("/app/logs") ? "/app/logs" : Path.Combine(AppContext.BaseDirectory, "logs");

Directory.CreateDirectory(internalLogDir);
InternalLogger.LogFile = Path.Combine(internalLogDir, $"{containerName}-internal-nlog.{DateTimeUtil.FormatDateTime(DateTime.Now, "yyyyMMdd")}.log");

var logger = LogManager.Setup().LoadConfigurationFromFile("nlog.config").GetCurrentClassLogger();
try
{
    logger.Info("******* Application starting *******");

    var builder = WebApplication.CreateBuilder(args);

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

    // 配置 Data Protection 金鑰存放與選擇性憑證靜態加密
    var configuredKeyDir = builder.Configuration["DataProtection:KeyDirectory"];
    var dataProtectionKeyDir = !Util.IsEmpty(configuredKeyDir)
        ? configuredKeyDir!
        : Directory.Exists("/root/.aspnet/DataProtection-Keys")
            ? "/root/.aspnet/DataProtection-Keys"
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

    // 配置速率限制（全站代理入口 + 登入端點專屬嚴格滑動視窗策略）
    var globalPermitLimit = builder.Configuration.GetValue<int?>("RateLimiting:GlobalPermitLimit") ?? 200;
    var globalWindowSeconds = builder.Configuration.GetValue<int?>("RateLimiting:GlobalWindowSeconds") ?? 60;
    var loginPermitLimit = builder.Configuration.GetValue<int?>("RateLimiting:LoginPermitLimit") ?? 10;
    var loginWindowSeconds = builder.Configuration.GetValue<int?>("RateLimiting:LoginWindowSeconds") ?? 60;

    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = async (context, ct) =>
        {
            var clientIp = HttpUtil.GetClientIp(context.HttpContext);
            logger.Warn(
                "[SSO_RATE_LIMITED] Request rejected by rate limiter. ClientIp={ClientIp}, Path={Path}",
                clientIp,
                context.HttpContext.Request.Path.Value ?? string.Empty);

            context.HttpContext.Response.ContentType = "application/json";
            var response = new ResponseEntity(null, SsoProxyCode.TooManyRequests, 0);
            await context.HttpContext.Response.WriteAsJsonAsync(response, ct);
        };

        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
        {
            if (httpContext.Request.Path.Equals("/health", StringComparison.OrdinalIgnoreCase))
            {
                return RateLimitPartition.GetNoLimiter("health");
            }

            var partitionKey = HttpUtil.GetClientIp(httpContext);
            if (Util.IsEmpty(partitionKey))
            {
                partitionKey = "unknown";
            }

            return RateLimitPartition.GetSlidingWindowLimiter(partitionKey, _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = globalPermitLimit > 0 ? globalPermitLimit : 200,
                Window = TimeSpan.FromSeconds(globalWindowSeconds > 0 ? globalWindowSeconds : 60),
                SegmentsPerWindow = 4,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });

        options.AddPolicy("login", httpContext =>
        {
            var partitionKey = $"login:{HttpUtil.GetClientIp(httpContext)}";
            return RateLimitPartition.GetSlidingWindowLimiter(partitionKey, _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = loginPermitLimit > 0 ? loginPermitLimit : 10,
                Window = TimeSpan.FromSeconds(loginWindowSeconds > 0 ? loginWindowSeconds : 60),
                SegmentsPerWindow = 4,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });
    });

    // 1.註冊 HttpClient factory，供其他需要注入 HttpClient 的服務使用
    builder.Services.AddHttpClient();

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
    builder.Services.AddSingleton<ssoproxy.Services.Auth.ISsoCookieService, ssoproxy.Services.Auth.SsoCookieService>();
    builder.Services.AddSingleton<ssoproxy.Services.Auth.ICaptchaService, ssoproxy.Services.Auth.CaptchaService>();
    builder.Services.AddSingleton<ssoproxy.Services.Auth.ILoginService, ssoproxy.Services.Auth.LoginService>();
    builder.Services.AddSingleton<ssoproxy.Services.Auth.ITokenService, ssoproxy.Services.Auth.TokenService>();

    // 5. 註冊 YARP 動態組態提供者與初始化服務（啟動後由 DB 載入並同步寫入 Redis）
    var dynamicProxyConfigProvider = new DynamicProxyConfigProvider();
    builder.Services.AddSingleton(dynamicProxyConfigProvider);
    builder.Services.AddSingleton<IProxyConfigProvider>(dynamicProxyConfigProvider);
    builder.Services.AddSingleton<IReverseProxyConfigService, ReverseProxyConfigService>();
    builder.Services.AddReverseProxy();

    // 6. 註冊模擬資料
    //  讀取 mode 並判斷是否為 developer 模式
    var mode = builder.Configuration.GetValue<string>("runtimeMode");
    logger.Info("run mode: {}", mode);
    var isDeveloper = string.Equals(mode, "developer", StringComparison.OrdinalIgnoreCase);

    //  依模式決定是否載入 fakeData
    Dictionary<string, UserAccountSet> fakeData;

    if (isDeveloper)
    {
        // 自動將 appsettings.json 裡的 fakeData 區段轉為強型別 Dictionary
        fakeData = builder.Configuration
            .GetSection("fakeData")
            .Get<Dictionary<string, UserAccountSet>>() ?? new();
    }
    else
    {
        // 非 developer 模式回傳空字典，確保安全性與防呆
        fakeData = new Dictionary<string, UserAccountSet>();
    }

    logger.Debug("fake data: {FakeData}", fakeData);

    //  註冊為 Singleton 供全站 Service / Controller 注入使用
    builder.Services.AddSingleton(fakeData);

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

    // 正式環境或顯式啟用時強制套用 HSTS 與 HTTPS 重導向
    var enableHttpsEnforcement = !app.Environment.IsDevelopment()
        || app.Configuration.GetValue<bool>("Security:EnableHttpsEnforcement");
    if (enableHttpsEnforcement)
    {
        app.UseHsts();
        app.UseHttpsRedirection();
    }

    // 靜態檔案支援 (放行 CSS/JS 等靜態資源載入)
    app.UseStaticFiles();

    // 啟用速率限制中介軟體
    app.UseRateLimiter();

    // 7. 建立統一安全過濾器，先攔截可疑的 URL / Header / Query / Form 輸入，再執行身份驗證
    app.UseMiddleware<SecurityFilterMiddleware>();

    // 8. 全局防禦 Middleware (包含由 IPathValidatorService 處理的免檢驗過濾，以及 Token 驗證)
    app.UseMiddleware<GlobalDefenseMiddleware>();

    // 9.設定 MVC 預設路由，優先處理登入頁等本機 Controller 路由
    app.MapControllerRoute(
        name: "default",
        pattern: "Home/{action=Index}/{id?}");

    // 設定 YARP Reverse Proxy 路由 (再處理 host-based 轉發)
    app.MapReverseProxy();

    // 10. 註冊health check endpoint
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
