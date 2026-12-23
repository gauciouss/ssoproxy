using gd.Util;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using NLog;
using ssoproxymgr.Filters;

LoadDotEnvIfPresent();

var Logger = LogManager.Setup().LoadConfigurationFromFile("nlog.config").GetCurrentClassLogger();
var builder = WebApplication.CreateBuilder(args);

// 若 ConnectionStrings:MSSQL 未直接設定，則由 .env 注入的環境變數組合資料庫連線字串
if (Util.IsEmpty(builder.Configuration.GetConnectionString("MSSQL")))
{
    var sqlServerAddr = Environment.GetEnvironmentVariable("SQLSERVER_ADDR");
    var mssqlUser = Environment.GetEnvironmentVariable("MSSQL_APP_USER");
    var mssqlPassword = Environment.GetEnvironmentVariable("MSSQL_PASSWORD");
    var mssqlDatabase = Environment.GetEnvironmentVariable("MSSQL_DATABASE");
    var trustServerCert = Environment.GetEnvironmentVariable("MSSQL_TRUST_SERVER_CERTIFICATE");
    var encryptDb = Environment.GetEnvironmentVariable("MSSQL_ENCRYPT");

    if (!Util.IsEmpty(sqlServerAddr) && !Util.IsEmpty(mssqlUser) && !Util.IsEmpty(mssqlPassword))
    {
        var dbName = Util.IsEmpty(mssqlDatabase) ? "sso" : mssqlDatabase!.Trim();
        var trustCertValue = string.Equals(trustServerCert?.Trim(), "true", StringComparison.OrdinalIgnoreCase)
            ? "True"
            : "False";
        var encryptValue = string.Equals(encryptDb?.Trim(), "false", StringComparison.OrdinalIgnoreCase)
            ? "False"
            : "True";

        var composedConnStr = $"Server={sqlServerAddr!.Trim()};Database={dbName};User Id={mssqlUser!.Trim()};Password={mssqlPassword};TrustServerCertificate={trustCertValue};Encrypt={encryptValue};MultipleActiveResultSets=True;";        
        Logger.Info("MSSQL Connection String: {ConnectionString}", composedConnStr);

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MSSQL"] = composedConnStr
        });
    }
}

var sessionIdleMinutes = builder.Configuration.GetValue<int?>("Session:IdleTimeoutMinutes") ?? 30;

builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.Cookie.Name = "ssoproxymgr.session";
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.IdleTimeout = TimeSpan.FromMinutes(sessionIdleMinutes > 0 ? sessionIdleMinutes : 30);
});

builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add<SessionAuthorizeFilter>();
});
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("SsoproxyInternal")
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = false
    });
builder.Services.AddHttpContextAccessor();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/Login";
        options.Cookie.Name = "ssoproxymgr.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Events.OnRedirectToLogin = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }

            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddSingleton<ssoproxymgr.Repository.SqlConnectionFactory>();
builder.Services.AddSingleton<ssoproxymgr.Repository.Proxy.IReverseProxyConfigDao, ssoproxymgr.Repository.Proxy.ReverseProxyConfigDao>();
builder.Services.AddSingleton<ssoproxymgr.Repository.BulletinBoard.IBulletinBoardDao, ssoproxymgr.Repository.BulletinBoard.BulletinBoardDao>();
builder.Services.AddSingleton<ssoproxymgr.Repository.StopIndustry.IStopIndustryDao, ssoproxymgr.Repository.StopIndustry.StopIndustryDao>();
builder.Services.AddSingleton<ssoproxymgr.Services.ReverseProxyManagerService>();
builder.Services.AddSingleton<ssoproxymgr.Services.BulletinBoardService>();
builder.Services.AddSingleton<ssoproxymgr.Services.StopIndustryService>();
builder.Services.AddSingleton<ssoproxymgr.Services.ITokenManagerService, ssoproxymgr.Services.TokenManagerService>();

var app = builder.Build();

app.UseStaticFiles();
app.UseRouting();
app.UseSession();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();

static void LoadDotEnvIfPresent()
{
    var candidatePaths = new[]
    {
        Path.Combine(Directory.GetCurrentDirectory(), ".env"),
        Path.Combine(Directory.GetCurrentDirectory(), "..", ".env")
    };

    var envFile = candidatePaths.FirstOrDefault(File.Exists);
    if (envFile is null)
    {
        return;
    }

    foreach (var rawLine in File.ReadAllLines(envFile))
    {
        var line = rawLine.Trim();
        if (Util.IsEmpty(line) || line.StartsWith("#", StringComparison.Ordinal))
        {
            continue;
        }

        var separatorIndex = line.IndexOf('=');
        if (separatorIndex <= 0)
        {
            continue;
        }

        var key = line[..separatorIndex].Trim();
        var value = line[(separatorIndex + 1)..].Trim().Trim('"');
        if (!Util.IsEmpty(key) && Util.IsEmpty(Environment.GetEnvironmentVariable(key)))
        {
            Environment.SetEnvironmentVariable(key, value);
        }
    }
}
