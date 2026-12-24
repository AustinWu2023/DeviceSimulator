using System.Diagnostics;
using DeviceSimulator.Telemetry;
using MqttBrokerManagement;

namespace SimulatorWeb.Observability;

/// <summary>歷史資料的查詢追蹤：條件、筆數與耗時，不記錄每一筆資料。網頁不經過 API，所以在查詢介面記錄</summary>
internal static class QueryTracing
{
    private static readonly ActivitySource Source = new("DeviceSimulator.Queries");

    public static async Task<T> RunAsync<T>(string name, IEnumerable<(string Name, object? Value)> conditions, Func<Task<T>> query, Func<T, int> count)
    {
        // Blazor 的連線會維持很久，不接在它或已經結束的追蹤底下
        if (Activity.Current is { } current && (current.IsStopped || IsBlazorConnection(current))) Activity.Current = null;
        using var trace = Source.StartActivity($"query {name}");
        foreach (var (key, value) in conditions)
            if (value is not null) trace?.SetTag($"query.{key}", value is DateTimeOffset at ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") : value.ToString());
        try
        {
            var result = await query();
            trace?.SetTag("query.result.count", count(result));
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            trace?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            throw;
        }
    }

    private static bool IsBlazorConnection(Activity activity) =>
        activity.GetTagItem("url.path") is string path && path.StartsWith("/_blazor", StringComparison.OrdinalIgnoreCase);
}

/// <param name="nameOf">設備名稱，已刪除時為 null</param>
internal sealed class TracedTelemetryQuery(ITelemetryQuery inner, Func<Guid, string?> nameOf) : ITelemetryQuery
{
    public bool Enabled => inner.Enabled;

    public Task<IReadOnlyList<TelemetryMetric>> ListMetricsAsync(Guid sourceId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        QueryTracing.RunAsync("telemetry.metrics", Conditions(sourceId, null, from, to), () => inner.ListMetricsAsync(sourceId, from, to, ct), r => r.Count);

    public Task<TelemetrySeries> GetSeriesAsync(Guid sourceId, TelemetryMetric metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        QueryTracing.RunAsync("telemetry.series", Conditions(sourceId, metric, from, to), () => inner.GetSeriesAsync(sourceId, metric, from, to, ct), r => r.Points.Count);

    public Task<TelemetrySummary?> SummarizeAsync(Guid sourceId, TelemetryMetric metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        QueryTracing.RunAsync("telemetry.summary", Conditions(sourceId, metric, from, to), () => inner.SummarizeAsync(sourceId, metric, from, to, ct), r => (int)(r?.Count ?? 0));

    private IEnumerable<(string, object?)> Conditions(Guid sourceId, TelemetryMetric? metric, DateTimeOffset from, DateTimeOffset to) =>
        [("device", nameOf(sourceId)), ("device_id", sourceId), ("metric", metric?.Label), ("from", from), ("to", to)];
}

internal sealed class TracedProductionRunQuery(IProductionRunQuery inner, Func<Guid, string?> nameOf) : IProductionRunQuery
{
    public Task<ProductionRunPage> ListAsync(ProductionRunFilter filter, CancellationToken ct) =>
        QueryTracing.RunAsync("production_runs.list", [.. Conditions(filter), ("page", filter.Page), ("page_size", filter.PageSize)],
            () => inner.ListAsync(filter, ct), r => r.Items.Count);

    public Task<IReadOnlyList<ProductionSummary>> SummarizeAsync(ProductionRunFilter filter, CancellationToken ct) =>
        QueryTracing.RunAsync("production_runs.summary", Conditions(filter), () => inner.SummarizeAsync(filter, ct), r => r.Count);

    public Task<ProductionRunDefinition?> GetAsync(Guid id, CancellationToken ct) =>
        QueryTracing.RunAsync("production_runs.get", [("run_id", id)], () => inner.GetAsync(id, ct), r => r is null ? 0 : 1);

    // 只用來列出篩選選單，沒有條件
    public Task<IReadOnlyList<ProductionSource>> ListSourcesAsync(CancellationToken ct) => inner.ListSourcesAsync(ct);

    private IEnumerable<(string, object?)> Conditions(ProductionRunFilter f) =>
    [
        ("device", f.SourceId is { } id ? nameOf(id) : null), ("device_id", f.SourceId), ("device_type", f.SourceType),
        ("status", f.Status), ("from", f.From), ("to", f.To)
    ];
}
