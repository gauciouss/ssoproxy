using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using NLog;
using ssoproxymgr.Filters;

var Logger = LogManager.Setup().LoadConfigurationFromFile("nlog.config").GetCurrentClassLogger();
var builder = WebApplication.CreateBuilder(args);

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
