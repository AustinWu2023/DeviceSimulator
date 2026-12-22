using PlcSimulator.Models;

namespace PlcSimulator.Simulation;

/// <summary>
/// FANUC CNC 的加工循環：銑外框 → 鑽 4 孔 → 攻牙 4 孔，加工中持續重複。
/// 所有資料都由「狀態」與「循環執行到第幾秒」推算，因此主軸、進給、座標與狀態訊號互相一致。
/// 不是執行緒安全的，由 <see cref="PlcManager"/> 負責加鎖。
/// </summary>
public sealed class FanucCnc
{
    public const string ProgramName = "O1001";
    public const int AlarmNumber = 1001; // EX 警報（機台廠自訂）的號碼範圍為 1000～1999
    public const string AlarmMessage = "SPINDLE OVERHEAT";

    private const double RapidFeed = 10000; // 快速移動（mm/min）
    private const double ToolChangeSeconds = 3;

    // 工件原點在機械座標的位置（G54）
    private static readonly Point WorkOffset = new(-350, -220, -400);
    private static readonly IReadOnlyList<Segment> Path = BuildPath();

    /// <summary>完成一個循環（一件）需要的秒數</summary>
    public static double CycleLength { get; } = Path.Sum(s => s.Seconds);

    private double _cycleSeconds;
    private double _operationSeconds;
    private int _partCount;

    public FanucState State { get; private set; } = FanucState.Machining;

    public static FanucCnc Restore(FanucCncDefinition? def) => def is null ? new FanucCnc() : new FanucCnc
    {
        State = Enum.IsDefined(def.State) ? def.State : FanucState.Idle,
        _cycleSeconds = Math.Max(def.CycleSeconds, 0) % CycleLength,
        _operationSeconds = Math.Max(def.OperationSeconds, 0),
        _partCount = Math.Max(def.PartCount, 0)
    };

    public FanucCncDefinition ToDefinition() => new()
    {
        State = State,
        CycleSeconds = _cycleSeconds,
        OperationSeconds = _operationSeconds,
        PartCount = _partCount
    };

    /// <summary>
    /// 切換加工狀態，回傳是否有改變。只有進給保持可以從中斷的位置繼續；
    /// 待機、或從警報與緊急停止重新加工時，循環從頭開始（該件不計入件數）
    /// </summary>
    public bool SetState(FanucState state)
    {
        if (State == state) return false;
        if (state == FanucState.Idle || (state == FanucState.Machining && State != FanucState.FeedHold)) _cycleSeconds = 0;
        State = state;
        return true;
    }

    /// <summary>經過一段時間，只有加工中才會前進</summary>
    public void Advance(double seconds)
    {
        if (State != FanucState.Machining) return;
        var total = _cycleSeconds + seconds;
        _partCount += (int)(total / CycleLength);
        _cycleSeconds = total % CycleLength;
        _operationSeconds += seconds;
    }

    public static PlcDataType TypeOf(FanucSignal signal) => signal switch
    {
        FanucSignal.AutoOperation or FanucSignal.CycleStart or FanucSignal.FeedHold or FanucSignal.ServoReady
            or FanucSignal.Alarm or FanucSignal.EmergencyStop => PlcDataType.Bool,
        FanucSignal.RunStatus or FanucSignal.ProgramName or FanucSignal.AlarmMessage => PlcDataType.String,
        FanucSignal.SpindleSpeed or FanucSignal.AlarmNumber => PlcDataType.Int16,
        FanucSignal.ToolNumber or FanucSignal.PartCount or FanucSignal.CycleTime or FanucSignal.OperationTime => PlcDataType.Int32,
        _ => PlcDataType.Real
    };

    /// <summary>目前的值，數值一律為 decimal（與其他點位相同）</summary>
    public object ValueOf(FanucSignal signal)
    {
        var (segment, position) = Locate();
        var machining = State == FanucState.Machining;
        var spinning = machining || State == FanucState.FeedHold;
        var inCycle = spinning || (State == FanucState.Alarm && _cycleSeconds > 0);
        return signal switch
        {
            FanucSignal.AutoOperation => inCycle,
            FanucSignal.CycleStart => machining,
            FanucSignal.FeedHold => State == FanucState.FeedHold,
            FanucSignal.ServoReady => State != FanucState.EmergencyStop,
            FanucSignal.Alarm => State == FanucState.Alarm,
            FanucSignal.EmergencyStop => State != FanucState.EmergencyStop,
            FanucSignal.RunStatus => State switch
            {
                FanucState.Machining => "STRT",
                FanucState.FeedHold => "HOLD",
                FanucState.EmergencyStop => "EMG",
                _ => inCycle ? "STOP" : "****"
            },
            FanucSignal.ProgramName => ProgramName,
            FanucSignal.ToolNumber => (decimal)segment.Tool,
            // 轉速與負載加上小幅波動，較接近實際讀值
            FanucSignal.SpindleSpeed => spinning ? Round(segment.Spindle * Jitter(0.005), 0) : 0m,
            FanucSignal.SpindleLoad => spinning && segment.Spindle > 0
                ? Round((machining && segment.Cutting ? segment.Load : 5) * Jitter(0.1), 1) : 0m,
            FanucSignal.FeedRate => machining ? Round(segment.Feed, 0) : 0m,
            FanucSignal.AbsoluteX => Round(position.X, 3),
            FanucSignal.AbsoluteY => Round(position.Y, 3),
            FanucSignal.AbsoluteZ => Round(position.Z, 3),
            FanucSignal.MachineX => Round(position.X + WorkOffset.X, 3),
            FanucSignal.MachineY => Round(position.Y + WorkOffset.Y, 3),
            FanucSignal.MachineZ => Round(position.Z + WorkOffset.Z, 3),
            FanucSignal.PartCount => (decimal)_partCount,
            FanucSignal.CycleTime => (decimal)Math.Floor(_cycleSeconds),
            FanucSignal.OperationTime => (decimal)Math.Floor(_operationSeconds),
            FanucSignal.AlarmNumber => State == FanucState.Alarm ? (decimal)AlarmNumber : 0m,
            FanucSignal.AlarmMessage => State == FanucState.Alarm ? AlarmMessage : "",
            _ => throw new ArgumentOutOfRangeException(nameof(signal), signal, null)
        };
    }

    private static decimal Round(double value, int decimals) => Math.Round((decimal)value, decimals);

    private static double Jitter(double ratio) => 1 + (Random.Shared.NextDouble() * 2 - 1) * ratio;

    // ---------- 加工路徑 ----------

    private readonly record struct Point(double X, double Y, double Z);

    /// <summary>一段直線移動，或原地停留（換刀，Feed 為 0）</summary>
    private sealed record Segment(
        Point From, Point To, double Seconds, double Feed, int Tool, double Spindle, double Load, bool Cutting);

    private (Segment Segment, Point Position) Locate()
    {
        var t = _cycleSeconds;
        foreach (var s in Path)
        {
            if (t < s.Seconds) return (s, Interpolate(s, t / s.Seconds));
            t -= s.Seconds;
        }
        return (Path[^1], Path[^1].To); // 浮點誤差造成剛好在循環結尾
    }

    private static Point Interpolate(Segment s, double ratio) => new(
        s.From.X + (s.To.X - s.From.X) * ratio,
        s.From.Y + (s.To.Y - s.From.Y) * ratio,
        s.From.Z + (s.To.Z - s.From.Z) * ratio);

    private static List<Segment> BuildPath()
    {
        var home = new Point(0, 0, 100);
        Point[] holes = [new(20, 20, 5), new(180, 20, 5), new(180, 95, 5), new(20, 95, 5)];
        var path = new List<Segment>();
        var at = home;
        int tool = 0;
        double spindle = 0, load = 0;

        // 銑外框 200 × 115
        ChangeTool(1, 3000, 45);
        Rapid(new(0, 0, 5));
        Cut(new(0, 0, -2), 500);
        Cut(new(200, 0, -2), 1800);
        Cut(new(200, 115, -2), 1800);
        Cut(new(0, 115, -2), 1800);
        Cut(new(0, 0, -2), 1800);
        Rapid(home);

        ChangeTool(2, 1200, 30); // 鑽孔
        foreach (var hole in holes)
        {
            Rapid(hole);
            Cut(hole with { Z = -20 }, 300);
            Rapid(hole);
        }
        Rapid(at with { Z = home.Z });

        ChangeTool(3, 500, 20); // 攻牙 M8 × 1.25：進給 = 轉速 × 螺距，退刀也是切削進給
        foreach (var hole in holes)
        {
            Rapid(hole);
            Cut(hole with { Z = -15 }, 625);
            Cut(hole, 625);
        }
        Rapid(at with { Z = home.Z });
        Rapid(home);
        return path;

        void ChangeTool(int number, double rpm, double loadPercent)
        {
            (tool, spindle, load) = (number, rpm, loadPercent);
            path.Add(new(at, at, ToolChangeSeconds, 0, tool, 0, 0, false));
        }

        void Rapid(Point to) => Move(to, RapidFeed, cutting: false);
        void Cut(Point to, double feed) => Move(to, feed, cutting: true);

        void Move(Point to, double feed, bool cutting)
        {
            var length = Math.Sqrt(Math.Pow(to.X - at.X, 2) + Math.Pow(to.Y - at.Y, 2) + Math.Pow(to.Z - at.Z, 2));
            path.Add(new(at, to, length / feed * 60, feed, tool, spindle, load, cutting));
            at = to;
        }
    }
}
