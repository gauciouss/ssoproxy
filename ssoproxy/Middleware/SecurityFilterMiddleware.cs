using NLog;
using ssoproxy.Repository;

namespace ssoproxy.Middleware;

/// <summary>
/// SecurityFilterMiddleware 是一個 ASP.NET Core 中間件，用於攔截 HTTP 請求
/// 1. 檢查 URL、Query、Header、Cookie 和 Form 參數中是否存在可疑的 SQL 注入模式或是其他潛在的攻擊向量(如 XSS)。
/// 2. 如果檢測到可疑輸入，將返回 400 Bad Request 並記錄警告日誌
/// 3. 如果沒有檢測到可疑輸入，將請求傳遞給下一個中間件。
/// </summary>
public class SecurityFilterMiddleware
{
    private readonly RequestDelegate _next;
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public SecurityFilterMiddleware(RequestDelegate next)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
    }

    /// <summary>
    /// InvokeAsync 方法是中間件的主要邏輯，用於處理 HTTP 請求。
    /// </summary>
    /// <param name="context"></param>
    /// <returns></returns>
    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var suspiciousInputs = new List<string>();

        var path = request.Path.Value;
        if (!string.IsNullOrWhiteSpace(path) && SqlInjectionGuard.IsRequestValueSuspicious(path, 1024))
        {
            suspiciousInputs.Add("path");
        }

        // 檢查所有body內的參數內容是否構成SQLInjection
        foreach (var key in request.Query.Keys)
        {
            foreach (var value in request.Query[key])
            {

                Logger.Trace("Checking query parameter: {0}={1}", key, value);

                if (SqlInjectionGuard.IsRequestValueSuspicious(value, 1024))
                {
                    suspiciousInputs.Add($"query:{key}");
                    break;
                }
            }
        }

        // 檢查所有header內的參數內容是否構成SQLInjection
        foreach (var key in request.Headers.Keys)
        {
            foreach (var value in request.Headers[key])
            {
                Logger.Trace("Checking header: {0}={1}", key, value);
                if (SqlInjectionGuard.IsRequestValueSuspicious(value, 1024))
                {
                    suspiciousInputs.Add($"header:{key}");
                    break;
                }
            }
        }

        // 檢查所有cookies內的參數內容是否構成SQLInjection
        foreach (var key in request.Cookies.Keys)
        {
            Logger.Trace("Checking cookie: {0}={1}", key, request.Cookies[key]);
            if (SqlInjectionGuard.IsRequestValueSuspicious(request.Cookies[key], 1024))
            {
                suspiciousInputs.Add($"cookie:{key}");
            }
        }

        // 檢查form內的參數內容是否構成SQLInjection
        if (request.HasFormContentType)
        {
            try
            {
                var form = await request.ReadFormAsync();
                foreach (var key in form.Keys)
                {
                    foreach (var value in form[key])
                    {
                        Logger.Trace("Checking form parameter: {0}={1}", key, value);
                        if (SqlInjectionGuard.IsRequestValueSuspicious(value, 1024))
                        {
                            suspiciousInputs.Add($"form:{key}");
                            break;
                        }
                    }
                }
            }
            catch (InvalidOperationException)
            {
                // Some requests may not have a readable form payload; allow normal request flow to continue.
            }
        }

        //  檢查request body的參數內容是否構成
        if (suspiciousInputs.Count > 0)
        {
            var fieldList = string.Join(", ", suspiciousInputs.Distinct());
            Logger.Warn("Blocked suspicious request input. Path: {0}, Fields: {1}", request.Path.Value ?? string.Empty, fieldList);
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(new { error = "Invalid request input detected." });
            return;
        }

        await _next(context);
    }
}
