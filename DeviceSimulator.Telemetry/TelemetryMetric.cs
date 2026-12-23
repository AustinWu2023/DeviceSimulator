using MqttBrokerManagement;

namespace DeviceSimulator.Telemetry;

/// <summary>可以畫成趨勢圖的數值</summary>
/// <param name="Key">欄位名稱；PLC 點位為 tag:點位名稱</param>
/// <param name="Unit">單位，沒有時為空字串</param>
public sealed record TelemetryMetric(string Key, string Label, string Unit)
{
    private const string TagPrefix = "tag:";

    private static readonly IReadOnlyList<TelemetryMetric> Itri =
    [
        new("part_count", "件數", "件"),
        new("operation_seconds", "累計加工時間", "秒"),
        new("runtime_seconds", "累計開機時間", "秒"),
        new("cycle_seconds", "單次加工時間", "秒"),
        new("operating_status", "運轉狀態", ""),
        new("operating_mode", "加工模式", ""),
        new("alarm_status", "警報（1 為有警報）", "")
    ];

    private static readonly IReadOnlyList<TelemetryMetric> EnergyMeter =
    [
        new("current_ma", "電流", "mA"),
        new("power_w", "功率", "W"),
        new("voltage", "電壓", "V"),
        new("power_factor", "功率因數", ""),
        new("total_energy_kwh", "累計用電量", "kWh"),
        new("frequency", "頻率", "Hz")
    ];

    /// <summary>欄位固定的資料表；PLC 的點位由使用者自訂，不在這裡</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<TelemetryMetric>> ByTable { get; } =
        new Dictionary<string, IReadOnlyList<TelemetryMetric>>
        {
            [TelemetryTables.Itri] = Itri,
            [TelemetryTables.EnergyMeter] = EnergyMeter
        };

    internal string? TagName => Key.StartsWith(TagPrefix, StringComparison.Ordinal) ? Key[TagPrefix.Length..] : null;

    internal string Table => TagName is not null
        ? TelemetryTables.Plc
        : ByTable.First(t => t.Value.Any(m => m.Key == Key)).Key;

    internal static TelemetryMetric OfTag(string name) => new(TagPrefix + name, name, "");

    /// <summary>依 Key 取得，不存在時回傳 null</summary>
    public static TelemetryMetric? Find(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        if (key.StartsWith(TagPrefix, StringComparison.Ordinal)) return key.Length > TagPrefix.Length ? OfTag(key[TagPrefix.Length..]) : null;
        return ByTable.Values.SelectMany(m => m).FirstOrDefault(m => m.Key == key);
    }
}
