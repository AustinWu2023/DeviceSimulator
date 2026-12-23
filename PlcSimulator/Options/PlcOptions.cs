namespace PlcSimulator.Options;

/// <summary>對應設定檔的 Plc 區段</summary>
public sealed class PlcOptions
{
    /// <summary>新增 PLC 時預設的發送間隔（毫秒）</summary>
    public int IntervalMs { get; set; } = 1000;
}
