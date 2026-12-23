using System.ComponentModel;
using System.Globalization;
using DeviceSimulator.Telemetry;
using MqttBrokerManagement;

namespace SimulatorWeb.Assistant;

public enum ProductionGrouping { Total, Device, Day }

/// <summary>歷史的查詢，只有能查看歷史的角色可以使用。加總與平均都由程式計算，不讓模型計算</summary>
public sealed class HistoryQueries(IProductionRunQuery runs, ITelemetryQuery telemetry, StatusQueries status, TimeProvider time)
{
    private const int MaxRuns = 20;
    private const int MaxGroups = 50;
    private const int MaxDays = 31;
    private static readonly string[] AllDevices = ["全部", "所有", "全部設備", "所有設備", "all"]; // 模型有時會這樣表示不指定
    private const string DateHelp = "日期 yyyy-MM-dd";

    [Description("列出每一次生產的開始、結束、產量與警報次數，最近的在最前面，最多 20 筆。需要合計或比較產量時改用 summarize_production。")]
    public async Task<ToolData> ListProductionRunsAsync(
        [Description("設備名稱，不指定則全部")] string? deviceName = null,
        [Description(DateHelp + "，從這天開始的生產，不指定則不限")] string? from = null,
        [Description(DateHelp + "，到這天為止（包含），不指定則不限")] string? to = null,
        [Description("Running 加工中、Paused 暫停中、Finished 已結束，不指定則全部")] ProductionRunStatus? state = null,
        CancellationToken ct = default)
    {
        var source = await FindSourceAsync(deviceName, ct);
        var (start, end) = (ParseDate(from), ParseDate(to));
        if (start > end) throw new ToolInputException("開始日期不能晚於結束日期");
        var page = await runs.ListAsync(new(source?.Id, Status: state, From: StartOf(start), To: StartOf(end?.AddDays(1)), PageSize: MaxRuns), ct);
        return new("生產紀錄", Scope(source?.Name, start, end), ["設備", "開始", "結束", "狀態", "產量", "加工時間", "暫停時間", "警報次數"],
            [.. page.Items.Select(r => new[]
            {
                r.SourceName, Text(r.StartedAt), r.EndedAt is { } ended ? Text(ended) : "尚未結束", StatusText(r.Status),
                r.PartCount.ToString(), Duration(r.ActiveSeconds), Duration(r.PausedSeconds), r.AlarmCount.ToString()
            })], page.Total, page.Total > page.Items.Count ? $"共 {page.Total} 筆，只列出最近 {page.Items.Count} 筆，合計請用 summarize_production" : "");
    }

    [Description("計算一段期間的產量合計、生產次數、加工時間與警報次數。詢問生產幾件、產量最多、每天產量時使用。")]
    public async Task<ToolData> SummarizeProductionAsync(
        [Description(DateHelp + "，期間的第一天")] string from,
        [Description(DateHelp + "，期間的最後一天（包含）。只查一天時和 from 相同")] string to,
        [Description("設備名稱，不指定則全部")] string? deviceName = null,
        [Description("Total 只要合計、Device 依設備分組並由多到少排列、Day 依日期分組（最多 31 天）")] ProductionGrouping groupBy = ProductionGrouping.Device,
        CancellationToken ct = default)
    {
        var source = await FindSourceAsync(deviceName, ct);
        if (ParseDate(from) is not { } start || ParseDate(to) is not { } end) throw new ToolInputException("請提供開始與結束日期，格式 yyyy-MM-dd");
        if (start > end) throw new ToolInputException("開始日期不能晚於結束日期");
        if (groupBy is ProductionGrouping.Day && end.DayNumber - start.DayNumber >= MaxDays) throw new ToolInputException($"依日期分組一次最多 {MaxDays} 天");

        Task<IReadOnlyList<ProductionSummary>> Query(DateOnly first, DateOnly last) =>
            runs.SummarizeAsync(new(source?.Id, From: StartOf(first), To: StartOf(last.AddDays(1))), ct);

        List<(string Name, IReadOnlyList<ProductionSummary> Items)> groups = [];
        if (groupBy is ProductionGrouping.Day)
            for (var day = start; day <= end; day = day.AddDays(1)) groups.Add((day.ToString("yyyy-MM-dd"), await Query(day, day)));
        else
        {
            var items = await Query(start, end);
            if (groupBy is ProductionGrouping.Device) groups.AddRange(items.OrderByDescending(i => i.PartCount).Select(i => (i.SourceName, (IReadOnlyList<ProductionSummary>)[i])));
            else groups.Add(("合計", items));
        }

        var all = groups.SelectMany(g => g.Items).ToList();
        return new("產量統計", Scope(source?.Name, start, end), [groupBy is ProductionGrouping.Day ? "日期" : "設備", "產量", "生產次數", "加工時間", "暫停時間", "警報次數"],
            [.. groups.Take(MaxGroups).Select(g => new[]
            {
                g.Name, g.Items.Sum(i => (long)i.PartCount).ToString(), g.Items.Sum(i => i.Runs).ToString(),
                Duration(g.Items.Sum(i => i.ActiveSeconds)), Duration(g.Items.Sum(i => i.PausedSeconds)), g.Items.Sum(i => i.AlarmCount).ToString()
            })], groups.Count, $"合計產量 {all.Sum(i => (long)i.PartCount)} 件，{all.Sum(i => i.Runs)} 次生產，警報 {all.Sum(i => i.AlarmCount)} 次。以生產開始的日期計算");
    }

    [Description("計算某台設備的某個數值在一段期間的平均、最小與最大值，例如電流、功率、電壓、點位的值。一次最多 72 小時，資料保留 30 天。生產件數與產量不要用這個，改用 summarize_production。")]
    public async Task<ToolData> SummarizeMetricAsync(
        [Description("設備名稱")] string deviceName,
        [Description("數值的名稱，例：電流、功率、電壓、功率因數、累計用電量，PLC 與 CNC 為點位名稱")] string metric,
        [Description("開始，yyyy-MM-dd 或 yyyy-MM-ddTHH:mm")] string from,
        [Description("結束，格式同上。只有日期時包含當天整天")] string to,
        CancellationToken ct = default)
    {
        var source = await FindSourceAsync(deviceName, ct) ?? throw new ToolInputException("請提供設備名稱");
        var (start, end) = (ParseTime(from, endOfDay: false), ParseTime(to, endOfDay: true));
        var now = time.GetUtcNow();
        if (end > now) end = now;
        if (start >= end) throw new ToolInputException("開始時間必須早於結束時間，也不能是未來");
        if (end - start > ITelemetryQuery.MaxRange) throw new ToolInputException($"一次最多查詢 {ITelemetryQuery.MaxRange.TotalHours:0} 小時，請縮短期間");

        // 只能使用這台設備實際有的數值，不把模型提供的文字直接放進查詢
        var metrics = await telemetry.ListMetricsAsync(source.Id, start, end, ct);
        var text = metric.Trim();
        var found = metrics.FirstOrDefault(m => Same(m.Label, text) || Same(m.Key, text)) ?? metrics.FirstOrDefault(m => m.Label.Contains(text, StringComparison.OrdinalIgnoreCase));
        if (text.Length == 0 || found is null)
            throw new ToolInputException(metrics.Count == 0 ? "這段期間沒有記錄到這台設備的數據"
                : $"沒有這個數值，可以查詢：{string.Join("、", metrics.Take(40).Select(m => PromptGuard.Clean(m.Label, 60)))}");

        var result = await telemetry.SummarizeAsync(source.Id, found, start, end, ct);
        string Number(double value) => $"{Math.Round(value, 3).ToString(CultureInfo.InvariantCulture)} {found.Unit}".TrimEnd();
        return new("數據統計", $"{source.Name}，{Text(start)}～{Text(end)}", ["數值", "平均", "最小", "最大", "資料筆數", "第一筆時間", "最後一筆時間"],
            result is null ? [] : [[found.Label, Number(result.Average), Number(result.Min), Number(result.Max), result.Count.ToString(), Text(result.First), Text(result.Last)]],
            result is null ? 0 : 1, result is null ? "這段期間沒有資料" : "只計算有發送的期間");
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>目前的設備，以及已刪除但仍有生產紀錄的設備</summary>
    private async Task<ProductionSource?> FindSourceAsync(string? name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || AllDevices.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase)) return null;
        var current = status.Names().ToList();
        var ids = current.Select(d => d.Id).ToHashSet();
        var deleted = (await runs.ListSourcesAsync(ct)).Where(s => !ids.Contains(s.Id)).Select(s => (s.Id, s.Name));
        // 同名的設備以現有的為準
        var names = current.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = NameMatcher.Find(current.Concat(deleted.Where(d => !names.Contains(d.Name))), d => d.Name, name);
        return new(found.Id, default, found.Name);
    }

    private static DateOnly? ParseDate(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null
        : DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year is >= 2000 and < 2100 ? date
        : throw new ToolInputException("日期格式必須是 yyyy-MM-dd");

    private DateTimeOffset ParseTime(string text, bool endOfDay)
    {
        string[] formats = ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"];
        if (DateTime.TryParseExact(text.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) && at.Year is >= 2000 and < 2100) return Local(at);
        var date = ParseDate(text) ?? throw new ToolInputException("請提供開始與結束時間");
        return StartOf(endOfDay ? date.AddDays(1) : date)!.Value;
    }

    private DateTimeOffset? StartOf(DateOnly? date) => date is { } d ? Local(d.ToDateTime(TimeOnly.MinValue)) : null;

    private DateTimeOffset Local(DateTime at) => new(at, time.LocalTimeZone.GetUtcOffset(at));

    private string Text(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, time.LocalTimeZone).ToString("yyyy-MM-dd HH:mm");

    private static string Scope(string? device, DateOnly? from, DateOnly? to) => $"{device ?? "所有設備"}，{(from, to) switch
    {
        (null, null) => "不限日期",
        ({ } a, { } b) when a == b => $"{a:yyyy-MM-dd} 開始的生產",
        ({ } a, { } b) => $"{a:yyyy-MM-dd}～{b:yyyy-MM-dd} 開始的生產",
        ({ } a, null) => $"{a:yyyy-MM-dd} 之後開始的生產",
        (null, { } b) => $"{b:yyyy-MM-dd} 以前開始的生產"
    }}";

    private static string StatusText(ProductionRunStatus state) => state switch
    {
        ProductionRunStatus.Running => "加工中",
        ProductionRunStatus.Paused => "暫停中",
        _ => "已結束"
    };

    private static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }
}
