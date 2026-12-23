namespace MqttBrokerManagement;

/// <summary>設備數據的資料表名稱</summary>
public static class TelemetryTables
{
    public const string Itri = "itri_telemetry";
    public const string EnergyMeter = "energy_telemetry";
    public const string Plc = "plc_telemetry";
}

/// <summary>一次發送要記錄的數值，由各模組從自己的資料轉換</summary>
/// <param name="Fields">欄位名稱與值，值必須是 long、double、bool 或 string。同一個欄位的型別不可改變</param>
/// <param name="TagName">PLC 的點位名稱，其他設備為 null</param>
public sealed record TelemetryRow(string Table, string SourceName, IReadOnlyDictionary<string, object> Fields, string? TagName = null);

/// <param name="Time">資料產生的時間</param>
/// <param name="Published">MQTT 是否發送成功</param>
public sealed record TelemetryEntry(DateTimeOffset Time, Guid SourceId, bool Published, TelemetryRow Row);

/// <summary>接收設備數據。呼叫後必須立即返回，不可影響發送</summary>
public interface ITelemetrySink
{
    void Record(TelemetryEntry entry);
}

/// <summary>沒有設定儲存位置時使用，不做任何事</summary>
internal sealed class NullTelemetrySink : ITelemetrySink
{
    public void Record(TelemetryEntry entry) { }
}
