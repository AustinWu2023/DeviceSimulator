namespace EnergyMeterSimulator.Options;

/// <summary>對應設定檔的 CurrentLoop 區段</summary>
public sealed class EnergyMeterOptions
{
    /// <summary>新增電流環時預設的發送間隔（毫秒）</summary>
    public int IntervalMs { get; set; } = 3000;
}
