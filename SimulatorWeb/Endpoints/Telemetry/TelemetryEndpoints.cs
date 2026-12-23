using DeviceSimulator.Telemetry;
using FastEndpoints;
using SimulatorWeb.Accounts;

namespace SimulatorWeb.Endpoints.Telemetry;

/// <summary>設備數據 API 共用：路由 /api/telemetry、Swagger 標籤、需要「歷史」權限。只能查詢</summary>
public sealed class TelemetryGroup : Group
{
    public TelemetryGroup()
    {
        Configure("telemetry", ep =>
        {
            ep.Policies(Policies.ViewHistory);
            ep.Description(d => d.WithTags("Telemetry").Produces(503));
        });
    }
}

public class TelemetryRangeRequest
{
    /// <summary>設備 Id（路由參數），已刪除的設備也可以查</summary>
    public Guid SourceId { get; set; }

    /// <summary>開始時間（ISO 8601），不帶則為結束時間的前一小時</summary>
    public DateTimeOffset? From { get; set; }

    /// <summary>結束時間（ISO 8601），不帶則為現在。一次最多 72 小時</summary>
    public DateTimeOffset? To { get; set; }

    internal (DateTimeOffset From, DateTimeOffset To) Range(DateTimeOffset now)
    {
        var to = To ?? now;
        return (From ?? to.AddHours(-1), to);
    }
}

public sealed class TelemetrySeriesRequest : TelemetryRangeRequest
{
    /// <summary>數值的 key，由 /metrics 取得。例：current_ma；PLC 點位為 tag:點位名稱</summary>
    public string Metric { get; set; } = "";
}

/// <summary>一個數值的趨勢</summary>
/// <param name="Metric">數值的 key</param>
/// <param name="Label">名稱</param>
/// <param name="Unit">單位，沒有時為空字串</param>
/// <param name="BucketSeconds">每一點合併了幾秒的資料</param>
/// <param name="Points">依時間排列；沒有資料的時段不會有點</param>
public sealed record TelemetrySeriesResponse(string Metric, string Label, string Unit, int BucketSeconds, IReadOnlyList<TelemetryPoint> Points);

/// <summary>共用的時間範圍檢查與連線錯誤處理</summary>
public abstract class TelemetryEndpoint<TRequest, TResponse>(ITelemetryQuery telemetry, TimeProvider time)
    : Endpoint<TRequest, TResponse> where TRequest : TelemetryRangeRequest, new()
{
    protected ITelemetryQuery Telemetry => telemetry;

    protected abstract Task<TResponse> QueryAsync(TRequest req, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    public sealed override async Task HandleAsync(TRequest req, CancellationToken ct)
    {
        var (from, to) = req.Range(time.GetUtcNow());
        if (from >= to) ThrowError("from 必須早於 to");
        if (to - from > ITelemetryQuery.MaxRange) ThrowError($"一次最多查詢 {ITelemetryQuery.MaxRange.TotalHours} 小時");
        try
        {
            await Send.OkAsync(await QueryAsync(req, from, to, ct), ct);
        }
        catch (TelemetryUnavailableException ex)
        {
            await Send.ResultAsync(Results.Problem(ex.Message, statusCode: 503));
        }
    }
}

public sealed class ListTelemetryMetricsEndpoint(ITelemetryQuery telemetry, TimeProvider time)
    : TelemetryEndpoint<TelemetryRangeRequest, IReadOnlyList<TelemetryMetric>>(telemetry, time)
{
    public override void Configure()
    {
        Get("/{sourceId:guid}/metrics");
        Group<TelemetryGroup>();
        Summary(s => s.Summary = "列出設備在這段時間內有記錄的數值");
    }

    protected override Task<IReadOnlyList<TelemetryMetric>> QueryAsync(TelemetryRangeRequest req, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        Telemetry.ListMetricsAsync(req.SourceId, from, to, ct);
}

public sealed class GetTelemetryEndpoint(ITelemetryQuery telemetry, TimeProvider time)
    : TelemetryEndpoint<TelemetrySeriesRequest, TelemetrySeriesResponse>(telemetry, time)
{
    public override void Configure()
    {
        Get("/{sourceId:guid}");
        Group<TelemetryGroup>();
        Summary(s =>
        {
            s.Summary = "查詢一個數值的趨勢";
            s.Description = "資料太多時依時間合併，最多約 500 點，每點包含平均、最小與最大值。沒有設定或連不上 InfluxDB 時回 503。";
        });
    }

    protected override async Task<TelemetrySeriesResponse> QueryAsync(TelemetrySeriesRequest req, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        if (TelemetryMetric.Find(req.Metric) is not { } metric)
        {
            ThrowError("metric 不正確，請用 /metrics 取得可查詢的數值");
            return null!;
        }
        var s = await Telemetry.GetSeriesAsync(req.SourceId, metric, from, to, ct);
        return new(metric.Key, metric.Label, metric.Unit, s.BucketSeconds, s.Points);
    }
}
