using System.Text.Json;
using captchaservice.Core;
using captchaservice.Filters;
using captchaservice.Middleware;
using captchaservice.Repository.Redis;
using captchaservice.Services;
using gd.Core;
using gd.Extensions;
using gd.Util;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using NLog;
using NLog.Web;
using StackExchange.Redis;

var logger = LogManager.Setup().LoadConfigurationFromFile("nlog.config").GetCurrentClassLogger();
try
{
    logger.Info("******* CaptchaService starting *******");

    var builder = WebApplication.CreateBuilder(args);

    builder.WebHost.ConfigureKestrel(options =>
    {
        options.AddServerHeader = false;
    });

    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(options =>
    {
        options.IncludeScopes = true;
        options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
    });
    builder.Host.UseNLog();

    builder.Services.AddControllers()
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        });

    // 模型驗證失敗一律轉拋 GDException 交由 GlobalExceptionMiddleware 回傳標準 ResponseEntity
    builder.Services.Configure<ApiBehaviorOptions>(options =>
    {
        options.InvalidModelStateResponseFactory = _ =>
            throw new GDException(CaptchaExCode.InvalidRequestPayload);
    });

    // 註冊自動掃描元件（Services / Repository.Redis）
    var namespacesToScan = new[] { "captchaservice.Services", "captchaservice.Repository.Redis" };
    builder.Services.AddNamespaceComponents(namespacesToScan, ServiceLifetime.Singleton);

    // 明確註冊基礎設施與過濾器元件
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<ApiKeyAuthFilter>();
    builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    {
        var redisConnectionString = builder.Configuration.GetConnectionString("Redis");
        return CaptchaRedisConnector.Connect(redisConnectionString);
    });

    // 預先解析組態供 ForwardedHeaders 與 CORS 使用
    var bootstrapRegistry = new AppRegistryService(builder.Configuration);
    var trustedProxies = bootstrapRegistry.GetTrustedProxies();
    var allowedOrigins = bootstrapRegistry.GetAllowedOrigins().ToArray();

    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        foreach (var proxyIp in trustedProxies)
        {
            options.KnownProxies.Add(proxyIp);
        }
    });

    builder.Services.AddCors(options =>
    {
        options.AddPolicy("PublicCaptchaCors", policy =>
        {
            if (allowedOrigins.Length > 0)
            {
                policy.WithOrigins(allowedOrigins)
                    .WithMethods("POST", "OPTIONS")
                    .WithHeaders("Content-Type");
            }
        });
    });

    builder.Services.AddHealthChecks();

    var app = builder.Build();

    app.UseForwardedHeaders();

    // 基本安全標頭
    app.Use(async (context, next) =>
    {
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            return Task.CompletedTask;
        });
        await next();
    });

    app.UseMiddleware<GlobalExceptionMiddleware>();
    app.UseRouting();
    app.UseCors();

    app.MapControllers();
    app.MapGet("/health", () => Results.Ok(new { status = "Healthy" })).AllowAnonymous();

    logger.Info("CaptchaService startup complete. AllowedOriginsCount={Count}", allowedOrigins.Length);
    app.Run();
}
catch (Exception ex)
{
    logger.Error(ex, "CaptchaService terminated unexpectedly.");
    throw;
}
finally
{
    logger.Info("******* CaptchaService shutting down *******");
    LogManager.Shutdown();
}
