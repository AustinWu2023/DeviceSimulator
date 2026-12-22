namespace EnergyMeterSimulator.Options;

/// <summary>對應設定檔的 CurrentLoop 區段</summary>
public sealed class EnergyMeterOptions
{
    /// <summary>新增電流環時預設的發送間隔（毫秒）</summary>
    public int IntervalMs { get; set; } = 3000;
}

/// <summary>對應設定檔的 Storage 區段</summary>
public sealed class EnergyMeterStorageOptions
{
    /// <summary>電流環存檔路徑（相對路徑以 ContentRoot 為基準，容器內為 /app）</summary>
    public string CurrentLoopsFile { get; set; } = "data/current-loops.json";
}
