using gd.Extensions;
using gd.Util;
using NLog;
using NLog.Common;
using NLog.Web;
using ssoproxy.Middleware;
using ssoproxy.Proxy;
using ssoproxy.Repository;
using ssoproxy.Repository.Proxy;
using ssoproxy.Services.Proxy;
using Yarp.ReverseProxy.Configuration;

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

    // 註冊 HttpClient factory，供其他需要注入 HttpClient 的服務使用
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
    builder.Services.AddSingleton<ssoproxy.Services.Auth.ILoginService, ssoproxy.Services.Auth.LoginService>();
    builder.Services.AddSingleton<ssoproxy.Services.Auth.ITokenService, ssoproxy.Services.Auth.TokenService>();

    // 5. 註冊 YARP 動態組態提供者與初始化服務（啟動後由 DB 載入並同步寫入 Redis）
    var dynamicProxyConfigProvider = new DynamicProxyConfigProvider();
    builder.Services.AddSingleton(dynamicProxyConfigProvider);
    builder.Services.AddSingleton<IProxyConfigProvider>(dynamicProxyConfigProvider);
    builder.Services.AddSingleton<IReverseProxyConfigService, ReverseProxyConfigService>();
    builder.Services.AddReverseProxy();

    var app = builder.Build();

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

    // 靜態檔案支援 (放行 CSS/JS 等靜態資源載入)
    app.UseStaticFiles();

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
