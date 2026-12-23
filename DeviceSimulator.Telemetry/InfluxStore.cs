using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Grpc.Core;
using InfluxDB3.Client;
using InfluxDB3.Client.Config;
using InfluxDB3.Client.Write;
using Microsoft.Extensions.Options;
using MqttBrokerManagement;
using WriteOptions = InfluxDB3.Client.Config.WriteOptions;

namespace DeviceSimulator.Telemetry;

/// <summary>寫入設備數據</summary>
internal interface ITelemetryStore
{
    string Target { get; }

    /// <summary>建立資料庫，已存在時不做任何事</summary>
    Task PrepareAsync(CancellationToken ct);

    /// <exception cref="TelemetryRejectedException">內容不被接受，重試也不會成功</exception>
    Task WriteAsync(IReadOnlyCollection<TelemetryEntry> entries, CancellationToken ct);
}

internal sealed class TelemetryRejectedException(string message, Exception inner) : Exception(message, inner);

/// <summary>InfluxDB 3 的寫入與查詢</summary>
internal sealed class InfluxStore : ITelemetryStore, ITelemetryQuery, IDisposable
{
    private const string Retention = "30d";
    private const int MaxPoints = 500;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly InfluxOptions _options;
    private readonly InfluxDBClient _client;
    private readonly HttpClient _http;

    public InfluxStore(IOptions<InfluxOptions> options)
    {
        _options = options.Value;
        _client = new InfluxDBClient(new ClientConfig
        {
            Host = _options.Url,
            Token = _options.Token,
            Database = _options.Database,
            WriteTimeout = Timeout,
            QueryTimeout = Timeout,
            WriteOptions = new WriteOptions { AcceptPartial = true } // 只拒絕有問題的那幾筆
        });
        _http = new HttpClient { BaseAddress = new Uri(_options.Url.TrimEnd('/') + "/"), Timeout = Timeout };
        if (_options.Token.Length > 0) _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _options.Token);
    }

    public string Target => $"{_options.Url}/{_options.Database}";
    public bool Enabled => true;

    // ---------- 寫入 ----------

    /// <summary>一定要先建立：直接寫入也會自動建立資料庫，但資料會永久保留</summary>
    public async Task PrepareAsync(CancellationToken ct)
    {
        using var response = await _http.PostAsJsonAsync("api/v3/configure/database",
            new { db = _options.Database, retention_period = Retention }, ct);
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.Conflict) return;
        throw new HttpRequestException(
            $"無法建立資料庫 {_options.Database}（{(int)response.StatusCode}）：{await response.Content.ReadAsStringAsync(ct)}");
    }

    public async Task WriteAsync(IReadOnlyCollection<TelemetryEntry> entries, CancellationToken ct)
    {
        try
        {
            await _client.WritePointsAsync(entries.Select(ToPoint), cancellationToken: ct);
        }
        catch (InfluxDBApiException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity or HttpStatusCode.RequestEntityTooLarge)
        {
            throw new TelemetryRejectedException(ex.Message, ex);
        }
    }

    private static PointData ToPoint(TelemetryEntry e)
    {
        var point = PointData.Measurement(e.Row.Table)
            .SetTag("source_id", e.SourceId.ToString())
            .SetTag("source_name", e.Row.SourceName)
            .SetBooleanField("published", e.Published)
            .SetTimestamp(e.Time);
        if (e.Row.TagName is { } tag) point = point.SetTag("tag_name", tag);
        foreach (var (name, value) in e.Row.Fields)
        {
            point = value switch
            {
                double d => double.IsFinite(d) ? point.SetDoubleField(name, d) : point,
                long l => point.SetIntegerField(name, l),
                bool b => point.SetBooleanField(name, b),
                string s => point.SetStringField(name, s),
                _ => throw new ArgumentException($"欄位 {name} 的型別 {value.GetType().Name} 不支援")
            };
        }
        return point;
    }

    // ---------- 查詢 ----------

    public async Task<IReadOnlyList<TelemetryMetric>> ListMetricsAsync(Guid sourceId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var args = Args(sourceId, from, to);
        var tables = TelemetryMetric.ByTable.Select(async t =>
            (await QueryAsync($"SELECT time FROM {t.Key} WHERE {InRange} LIMIT 1", args, ct)).Count > 0 ? t.Value : []);
        var tags = QueryAsync($"SELECT DISTINCT tag_name FROM {TelemetryTables.Plc} WHERE {InRange} AND value IS NOT NULL ORDER BY tag_name", args, ct);

        var fixedMetrics = (await Task.WhenAll(tables)).SelectMany(m => m);
        return [.. fixedMetrics, .. (await tags).Select(row => TelemetryMetric.OfTag((string)row[0]))];
    }

    public async Task<TelemetrySeries> GetSeriesAsync(Guid sourceId, TelemetryMetric metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var bucket = Math.Max(1, (int)Math.Ceiling((to - from).TotalSeconds / MaxPoints));
        var (column, filter, args) = Select(sourceId, metric, from, to);
        var rows = await QueryAsync($"""
            SELECT bucket, avg(v), min(v), max(v) FROM (
                SELECT date_bin(INTERVAL '{bucket} seconds', time) AS bucket, CAST({column} AS DOUBLE) AS v
                FROM {metric.Table} WHERE {filter} AND {column} IS NOT NULL)
            GROUP BY bucket ORDER BY bucket
            """, args, ct);
        return new(metric, bucket, [.. rows.Select(r => new TelemetryPoint((DateTimeOffset)r[0], (double)r[1], (double)r[2], (double)r[3]))]);
    }

    public async Task<TelemetrySummary?> SummarizeAsync(Guid sourceId, TelemetryMetric metric, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var (column, filter, args) = Select(sourceId, metric, from, to);
        var rows = await QueryAsync($"""
            SELECT count(v), avg(v), min(v), max(v), min(time), max(time) FROM (
                SELECT time, CAST({column} AS DOUBLE) AS v
                FROM {metric.Table} WHERE {filter} AND {column} IS NOT NULL)
            """, args, ct);
        return rows is [var r] && Convert.ToInt64(r[0]) is > 0 and var count
            ? new(count, (double)r[1], (double)r[2], (double)r[3], (DateTimeOffset)r[4], (DateTimeOffset)r[5])
            : null;
    }

    /// <summary>欄位與資料表名稱只會來自 TelemetryMetric 的固定清單，其他輸入都用參數</summary>
    private static (string Column, string Filter, Dictionary<string, object> Args) Select(
        Guid sourceId, TelemetryMetric metric, DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from || to - from > ITelemetryQuery.MaxRange) throw new ArgumentOutOfRangeException(nameof(to), "時間範圍不正確");
        var args = Args(sourceId, from, to);
        if (metric.TagName is not { } tag) return (metric.Key, InRange, args);
        args["tag"] = tag;
        return ("value", $"{InRange} AND tag_name = $tag", args);
    }

    private const string InRange = "source_id = $id AND time >= $from::timestamp AND time < $to::timestamp";

    private static Dictionary<string, object> Args(Guid sourceId, DateTimeOffset from, DateTimeOffset to) => new()
    {
        ["id"] = sourceId.ToString(),
        ["from"] = from.UtcDateTime.ToString("O"),
        ["to"] = to.UtcDateTime.ToString("O")
    };

    private async Task<List<object[]>> QueryAsync(string sql, Dictionary<string, object> args, CancellationToken ct)
    {
        var rows = new List<object[]>();
        try
        {
            await foreach (var row in _client.Query(sql, namedParameters: args).WithCancellation(ct)) rows.Add(row!);
        }
        catch (RpcException ex) when (IsMissing(ex))
        {
            // 還沒有寫入過這種設備或欄位，等於沒有資料
        }
        catch (RpcException ex)
        {
            throw new TelemetryUnavailableException($"無法查詢 InfluxDB：{ex.Status.Detail}", ex);
        }
        return rows;
    }

    private static bool IsMissing(RpcException ex) =>
        ex.Status.Detail.Contains("' not found") || ex.Status.Detail.Contains("No field named") || ex.Status.Detail.Contains("database not found");

    public void Dispose()
    {
        _client.Dispose();
        _http.Dispose();
    }
}
