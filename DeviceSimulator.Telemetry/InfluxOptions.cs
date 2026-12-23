namespace DeviceSimulator.Telemetry;

/// <summary>設定區段 Telemetry:Influx</summary>
public sealed class InfluxOptions
{
    public const string Section = "Telemetry:Influx";

    /// <summary>例：http://localhost:8181。空的代表不記錄設備數據</summary>
    public string Url { get; set; } = "";
    public string Token { get; set; } = "";
    public string Database { get; set; } = "device_simulator";
}
