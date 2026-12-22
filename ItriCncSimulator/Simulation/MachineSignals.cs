namespace ItriCncSimulator.Simulation;

/// <summary>
/// 機台回報的模擬數值（Strategy）：不由生產控制決定、需要另外產生的部分。
/// 換成其他實作就能改變數值的產生方式，不需修改 <see cref="Device"/>。
/// </summary>
public interface IMachineSignals
{
    /// <summary>控制器是否連線中</summary>
    bool NextIsConnected();

    /// <summary>加工模式 0：JOG 1：MDI 2：MEM</summary>
    int NextOperatingMode();

    TimeSpan NextCycleTime();

    /// <summary>加工程式名稱，例：O1001</summary>
    string NextProgramName();
}

/// <summary>固定為連線中（要模擬離線請停止發送）；其他隨機產生：三種模式機率相同、Cycle Time 10 秒～10 分鐘</summary>
public sealed class RandomMachineSignals : IMachineSignals
{
    public bool NextIsConnected() => true;
    public int NextOperatingMode() => Random.Shared.Next(0, 3);
    public TimeSpan NextCycleTime() => TimeSpan.FromSeconds(Random.Shared.Next(10, 601));
    public string NextProgramName() => $"O{Random.Shared.Next(1, 10000):D4}";
}
