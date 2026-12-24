using System.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace SimulatorWeb.Observability;

/// <summary>把 API 收到與回傳的 JSON 寫進該次請求的追蹤。登入與帳號管理完全不記錄，因為內容有密碼</summary>
internal sealed class ApiContentMiddleware(RequestDelegate next)
{
    /// <summary>超過時不記錄，避免占用太多記憶體</summary>
    private const int MaxBytes = 1024 * 1024;
    private const string TooLarge = "（超過 1 MB，不記錄）";
    private static readonly string[] AccountRoutes = ["api/auth", "api/users"];

    public async Task InvokeAsync(HttpContext http)
    {
        if (http.Features.Get<IHttpActivityFeature>()?.Activity is not { IsAllDataRequested: true } trace || !IsRecorded(http.GetEndpoint()))
        {
            await next(http);
            return;
        }

        if (http.Request.Query.Count > 0) trace.SetTag("api.request.query", SensitiveContent.FromQuery(http.Request.Query));
        await RecordRequestAsync(http.Request, trace);

        var original = http.Response.Body;
        using var buffer = new MemoryStream();
        http.Response.Body = buffer;
        try
        {
            await next(http);
        }
        finally
        {
            http.Response.Body = original;
        }
        if (buffer.Length == 0) return;
        if (IsJson(http.Response.ContentType)) trace.SetTag("api.response.body", Describe(buffer));
        buffer.Position = 0;
        await buffer.CopyToAsync(original, http.RequestAborted);
    }

    /// <summary>用比對到的路由判斷，不受網址大小寫或寫法影響</summary>
    private static bool IsRecorded(Endpoint? endpoint) =>
        (endpoint as RouteEndpoint)?.RoutePattern.RawText?.TrimStart('/') is { } route
        && route.StartsWith("api/", StringComparison.OrdinalIgnoreCase)
        && !AccountRoutes.Any(a => route.StartsWith(a, StringComparison.OrdinalIgnoreCase));

    private static async Task RecordRequestAsync(HttpRequest request, Activity trace)
    {
        if (!IsJson(request.ContentType)) return;
        request.EnableBuffering();
        using var body = new MemoryStream();
        // 不一定有標示長度，所以邊讀邊檢查，超過就不再讀
        var chunk = new byte[16 * 1024];
        while (body.Length <= MaxBytes && await request.Body.ReadAsync(chunk, request.HttpContext.RequestAborted) is > 0 and var read)
            body.Write(chunk, 0, read);
        request.Body.Position = 0; // 讓 API 從頭讀取
        if (body.Length > 0) trace.SetTag("api.request.body", Describe(body));
    }

    private static string Describe(MemoryStream body) =>
        body.Length > MaxBytes ? TooLarge : SensitiveContent.FromJson(body.GetBuffer().AsSpan(0, (int)body.Length));

    private static bool IsJson(string? contentType) => contentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true;
}
