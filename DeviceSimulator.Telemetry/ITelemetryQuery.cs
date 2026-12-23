namespace DeviceSimulator.Telemetry;

/// <summary>查詢設備數據</summary>
public interface ITelemetryQuery
{
    /// <summary>InfluxDB 免費版一次查詢的範圍上限</summary>
    static readonly TimeSpan MaxRange = TimeSpan.FromHours(72);

    /// <summary>是否有設定 InfluxDB；false 時不可呼叫其他方法</summary>
    bool Enabled { get; }

    /// <summary>這段時間內有資料、可以畫成趨勢圖的數值</summary>
    /// <exception cref="TelemetryUnavailableException">連不上 InfluxDB</exception>
    Task<IReadOnlyList<TelemetryMetric>> ListMetricsAsync(Guid sourceId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);

    /// <summary>一個數值的趨勢，包含 from、不包含 to。資料太多時依時間合併，最多約 500 點</summary>
    /// <exception cref="TelemetryUnavailableException">連不上 InfluxDB</exception>
    Task<TelemetrySeries> GetSeriesAsync(Guid sourceId, TelemetryMetric metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);

    /// <summary>一個數值在期間內所有資料的平均、最小與最大，包含 from、不包含 to。沒有資料時為 null</summary>
    /// <exception cref="TelemetryUnavailableException">連不上 InfluxDB</exception>
    Task<TelemetrySummary?> SummarizeAsync(Guid sourceId, TelemetryMetric metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);
}

/// <param name="Count">資料筆數</param>
/// <param name="First">第一筆的時間</param>
/// <param name="Last">最後一筆的時間</param>
public sealed record TelemetrySummary(long Count, double Average, double Min, double Max, DateTimeOffset First, DateTimeOffset Last);

/// <param name="BucketSeconds">每一點合併了幾秒的資料</param>
public sealed record TelemetrySeries(TelemetryMetric Metric, int BucketSeconds, IReadOnlyList<TelemetryPoint> Points);

/// <param name="Time">這段時間的開頭</param>
public sealed record TelemetryPoint(DateTimeOffset Time, double Average, double Min, double Max);

public sealed class TelemetryUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

internal sealed class DisabledTelemetryQuery : ITelemetryQuery
{
    public bool Enabled => false;

    public Task<IReadOnlyList<TelemetryMetric>> ListMetricsAsync(Guid sourceId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        throw new TelemetryUnavailableException("沒有設定 InfluxDB，不記錄設備數據");

    public Task<TelemetrySeries> GetSeriesAsync(Guid sourceId, TelemetryMetric metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        throw new TelemetryUnavailableException("沒有設定 InfluxDB，不記錄設備數據");

    public Task<TelemetrySummary?> SummarizeAsync(Guid sourceId, TelemetryMetric metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        throw new TelemetryUnavailableException("沒有設定 InfluxDB，不記錄設備數據");
}
