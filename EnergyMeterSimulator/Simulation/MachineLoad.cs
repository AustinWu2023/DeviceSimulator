using System.Security.Cryptography;
using EnergyMeterSimulator.Models;

namespace EnergyMeterSimulator.Simulation;

/// <summary>某一刻的電力讀值（不含反接的正負號）</summary>
public readonly record struct PowerReading(double Voltage, double Current, double PowerFactor)
{
    public double Power => Voltage * Current * PowerFactor;
}

/// <summary>
/// 一台機台的用電模型：讀值完全由電流環 Id、設定、用電狀態與時間算出，不使用隨機數，相同條件會得到相同結果。
/// 每個電流環的各步驟長短與起始位置由 Id 決定，所以彼此不同步，但同一個電流環永遠固定（重啟後也相同）。
/// 這是依 CNC 加工的一般特性建立的模型，不是現場量測資料。
/// </summary>
public sealed class MachineLoad
{
    private const double RampSeconds = 2; // 切換步驟時，電流在 2 秒內平順變化

    // 每個步驟的長度是標準長度的 0.6～1.8 倍，整個循環約 80～240 秒
    private const double MinScale = 0.6;
    private const double MaxScale = 1.8;

    /// <summary>標準加工循環的步驟。負載 0 = 待機電流，1 = 運轉電流</summary>
    private static readonly (double Seconds, double Load)[] StandardCycle =
    [
        (6, 0.35),  // 快速定位
        (4, 0.60),  // 主軸加速
        (45, 1.00), // 粗加工
        (5, 0.35),  // 退刀、換刀
        (4, 0.55),  // 主軸加速
        (30, 0.65), // 精加工
        (5, 0.35),  // 退刀、換刀
        (20, 0.50), // 鑽孔
        (15, 0.05)  // 上下料
    ];

    private readonly (double Seconds, double Load)[] _cycle;
    private readonly double _offset; // 從循環的第幾秒開始

    public MachineLoad(Guid meterId)
    {
        // 用雜湊把 Id 轉成平均分布的固定數值（0～1）
        var hash = SHA256.HashData(meterId.ToByteArray());
        _cycle = [.. StandardCycle.Select((s, i) =>
            (s.Seconds * (MinScale + (MaxScale - MinScale) * hash[i] / 255.0), s.Load))];
        CycleSeconds = _cycle.Sum(s => s.Seconds);
        _offset = CycleSeconds * BitConverter.ToUInt16(hash, 30) / 65536.0;
    }

    /// <summary>這台機台一次加工循環的長度</summary>
    public double CycleSeconds { get; }

    /// <param name="now">目前時間，決定電網電壓的起伏</param>
    /// <param name="inState">進入目前用電狀態多久，決定加工循環走到哪一步</param>
    public PowerReading Read(EnergyMeterSettings settings, LoadState state, DateTimeOffset now, TimeSpan inState)
    {
        var seconds = _offset + Math.Max(0, inState.TotalSeconds);
        var current = state switch
        {
            LoadState.Running => settings.StandbyCurrent
                + (settings.RunningCurrent - settings.StandbyCurrent) * LoadAt(seconds),
            // 待機只有控制器、油壓與風扇，起伏很小
            LoadState.Standby => settings.StandbyCurrent * (1 + 0.02 * Wave(seconds, 45)),
            _ => 0
        };

        var ratio = Math.Min(1, current / settings.RunningCurrent);
        // 感應馬達的特性：輕載時功率因數低，負載越重越高（約 0.42～0.88）
        var powerFactor = current > 0 ? 0.42 + 0.46 * (1 - (1 - ratio) * (1 - ratio)) : 0;
        return new PowerReading(GridVoltage(settings.Voltage, now) * (1 - 0.01 * ratio), current, powerFactor);
    }

    /// <summary>電網頻率在 60 Hz 上下小幅變動，同一時間所有電流環相同</summary>
    public static double GridFrequency(DateTimeOffset now) => 60 + 0.02 * Wave(UnixSeconds(now), 97);

    /// <summary>電網電壓：深夜用電少時偏高、下午偏低，再加上數分鐘的小起伏；同一時間所有電流環同步變化</summary>
    private static double GridVoltage(double nominal, DateTimeOffset now)
    {
        var taipeiHour = now.ToOffset(TimeSpan.FromHours(8)).TimeOfDay.TotalHours;
        var daily = 0.01 * Math.Cos(2 * Math.PI * (taipeiHour - 3) / 24); // 凌晨 3 點最高、下午 3 點最低
        return nominal * (1 + daily + 0.003 * Wave(UnixSeconds(now), 420));
    }

    private double LoadAt(double seconds)
    {
        var t = seconds % CycleSeconds;
        var previous = _cycle[^1].Load;
        foreach (var (duration, load) in _cycle)
        {
            if (t < duration)
            {
                var level = previous + (load - previous) * Math.Min(1, t / RampSeconds);
                return level * (0.97 + 0.03 * Wave(seconds, 7)); // 切削力的起伏
            }
            t -= duration;
            previous = load;
        }
        return previous;
    }

    private static double UnixSeconds(DateTimeOffset now) => now.ToUnixTimeMilliseconds() / 1000.0;

    private static double Wave(double seconds, double period) => Math.Sin(2 * Math.PI * (seconds % period) / period);
}
