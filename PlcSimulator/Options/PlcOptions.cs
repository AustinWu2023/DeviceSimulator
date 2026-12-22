namespace PlcSimulator.Options;

/// <summary>對應設定檔的 Plc 區段</summary>
public sealed class PlcOptions
{
    /// <summary>新增 PLC 時預設的發送間隔（毫秒）</summary>
    public int IntervalMs { get; set; } = 1000;
}

/// <summary>對應設定檔的 Storage 區段</summary>
public sealed class PlcStorageOptions
{
    /// <summary>PLC 存檔路徑（相對路徑以 ContentRoot 為基準，容器內為 /app）</summary>
    public string PlcsFile { get; set; } = "data/plcs.json";
}
