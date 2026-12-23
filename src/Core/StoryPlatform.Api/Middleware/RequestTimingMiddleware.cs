namespace StoryPlatform.Api.Middleware;

/// <summary>
/// Ghi thời gian xử lý từng request API để tìm API chậm. Chỉ ghi mẫu đường dẫn (ví dụ <c>api/v1/x/{id:int}</c>),
/// không ghi đường dẫn thật, query, header, body, IP hay mã người dùng.
/// </summary>
public sealed class RequestTimingMiddleware(RequestDelegate next, ILoggerFactory loggers, TimeProvider clock)
{
    public const string Category = "RequestTiming";

    private const string Unmatched = "(unmatched)";
    private static readonly PathString[] SkippedPaths = ["/health", "/healthz", "/hubs", "/swagger"];
    private static readonly string[] KnownMethods = ["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD"];

    private readonly ILogger _logger = loggers.CreateLogger(Category);

    public Task InvokeAsync(HttpContext context) =>
        IsSkipped(context.Request) ? next(context) : MeasureAsync(context);

    private async Task MeasureAsync(HttpContext context)
    {
        var start = clock.GetTimestamp();
        var failed = true;
        try
        {
            await next(context);
            failed = false;
        }
        finally
        {
            _logger.LogInformation("RequestTiming Method={Method} Route={Route} Status={Status} DurationMs={DurationMs}",
                MethodName(context.Request.Method),
                (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? Unmatched,
                FinalStatus(context, failed),
                (long)clock.GetElapsedTime(start).TotalMilliseconds);
        }
    }

    // Kết nối SignalR kéo dài nên thời gian của nó không có ý nghĩa; health check chỉ gây nhiễu.
    private static bool IsSkipped(HttpRequest request) =>
        HttpMethods.IsOptions(request.Method) || Array.Exists(SkippedPaths, path => request.Path.StartsWithSegments(path));

    // Tên phương thức do client gửi nên chỉ ghi những tên đã biết.
    private static string MethodName(string method) =>
        Array.Find(KnownMethods, known => HttpMethods.Equals(known, method)) ?? "OTHER";

    private static int FinalStatus(HttpContext context, bool failed)
    {
        if (context.Response.HasStarted) return context.Response.StatusCode;
        if (context.RequestAborted.IsCancellationRequested) return StatusCodes.Status499ClientClosedRequest;
        return failed ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
    }
}
