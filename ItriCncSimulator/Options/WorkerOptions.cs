namespace ItriCncSimulator.Options;

public class WorkerOptions
{
    /// <summary>
    /// 新增設備時預設的發送間隔（毫秒），每台設備可在 Web UI 個別調整
    /// </summary>
    public int IntervalMs { get; set; } = 1000;
}
