namespace SimulatorWeb.Observability;

/// <summary>
/// 是否把內容寫進追蹤：AI 助理的對話、API 收到與回傳的內容、歷史資料的查詢條件。預設關閉，只供本機開發時查看。
/// 部署的 dev 環境也是 Development，所以另外要求接收端必須在同一台電腦，誤設時也不會把內容送出去。
/// </summary>
public sealed record ContentCapture(bool Enabled, string? IgnoredReason = null)
{
    public const string Setting = "Observability:CaptureContent";

    private static readonly string[] Endpoints =
    [
        "OTEL_EXPORTER_OTLP_ENDPOINT", "OTEL_EXPORTER_OTLP_TRACES_ENDPOINT",
        "OTEL_EXPORTER_OTLP_LOGS_ENDPOINT", "OTEL_EXPORTER_OTLP_METRICS_ENDPOINT"
    ];

    public static ContentCapture From(IConfiguration config, IHostEnvironment environment)
    {
        if (!config.GetValue(Setting, false)) return new(false);
        if (!environment.IsDevelopment()) return new(false, "不是開發環境");
        if (string.IsNullOrWhiteSpace(config[Endpoints[0]])) return new(false, "沒有啟用 OpenTelemetry");
        // 各種資料可以分別指定接收端，全部都要在本機
        var remote = Endpoints.FirstOrDefault(e => config[e] is { Length: > 0 } url && !IsLocal(url));
        return remote is null ? new(true) : new(false, $"{remote} 不是本機的位址");
    }

    private static bool IsLocal(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsLoopback;
}
