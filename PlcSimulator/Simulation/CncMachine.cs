using MqttBrokerManagement;
using PlcSimulator.Models;

namespace PlcSimulator.Simulation;

/// <summary>
/// CNC 的加工循環，各廠牌共用（差異在 <see cref="CncProfile"/>）：銑外框 → 鑽 4 孔 → 攻牙 4 孔，加工中持續重複。
/// 所有資料都由「狀態」與「循環執行到第幾秒」推算，因此主軸、進給、座標與狀態訊號互相一致。
/// 不是執行緒安全的，由 <see cref="PlcManager"/> 負責加鎖。
/// </summary>
public sealed class CncMachine(PlcCategory category)
{
    private const double RapidFeed = 10000; // 快速移動（mm/min）
    private const double ToolChangeSeconds = 3;

    // 工件原點在機械座標的位置（G54）
    private static readonly Point WorkOffset = new(-350, -220, -400);
    private static readonly IReadOnlyList<Segment> Path = BuildPath();

    /// <summary>完成一個循環（一件）需要的秒數</summary>
    public static double CycleLength { get; } = Path.Sum(s => s.Seconds);

    private readonly CncProfile _profile = CncProfile.Of(category)
        ?? throw new ArgumentOutOfRangeException(nameof(category), category, "不是 CNC");
    private double _cycleSeconds;
    private double _operationSeconds;
    private int _partCount;
    private CncAlarm? _alarm; // 只有警報狀態才有

    public CncState State { get; private set; } = CncState.Machining;

    /// <summary>
    /// 目前的生產狀況，用於生產紀錄：從開始加工到回到待機為一次生產。
    /// 進給保持、警報與緊急停止都算暫停；PLC 切換為 STOP 時循環不會前進，也算暫停
    /// </summary>
    public ProductionStatus ProductionOf(bool plcRunning) => new(
        InProgress: State != CncState.Idle,
        Pause: State switch
        {
            CncState.FeedHold => ProductionPauseReason.FeedHold,
            CncState.Alarm => ProductionPauseReason.Alarm,
            CncState.EmergencyStop => ProductionPauseReason.EmergencyStop,
            CncState.Machining when !plcRunning => ProductionPauseReason.PlcStop,
            _ => null
        },
        _partCount,
        _profile.ProgramName,
        ActiveAlarm is { } alarm ? new ProductionAlarm(alarm.Code, alarm.Message) : null);

    /// <summary>發生中的警報，沒有警報時為 null</summary>
    public CncAlarm? ActiveAlarm => State switch
    {
        CncState.Alarm => _alarm,
        CncState.EmergencyStop => _profile.EmergencyStopAlarm,
        _ => null
    };

    public static CncMachine Restore(PlcCategory category, CncDefinition? def) => def is null ? new(category) : new(category)
    {
        State = Enum.IsDefined(def.State) ? def.State : CncState.Idle,
        _alarm = def.State == CncState.Alarm ? CncProfile.Of(category)!.FindAlarm(def.AlarmCode) ?? CncProfile.Of(category)!.Alarms[0] : null,
        _cycleSeconds = Math.Max(def.CycleSeconds, 0) % CycleLength,
        _operationSeconds = Math.Max(def.OperationSeconds, 0),
        _partCount = Math.Max(def.PartCount, 0)
    };

    public CncDefinition ToDefinition() => new()
    {
        State = State,
        CycleSeconds = _cycleSeconds,
        OperationSeconds = _operationSeconds,
        PartCount = _partCount,
        AlarmCode = _alarm?.Code
    };

    /// <summary>
    /// 切換加工狀態，回傳是否有改變。只有進給保持可以從中斷的位置繼續；
    /// 待機、或從警報與緊急停止重新加工時，循環從頭開始（該件不計入件數）
    /// </summary>
    /// <param name="alarm">切換為警報時要觸發的警報，不指定時維持原本的警報或使用第一種；其他狀態不使用</param>
    public bool SetState(CncState state, CncAlarm? alarm = null)
    {
        alarm = state == CncState.Alarm ? alarm ?? _alarm ?? _profile.Alarms[0] : null;
        if (State == state && _alarm == alarm) return false;
        _alarm = alarm;
        if (state == CncState.Idle || (state == CncState.Machining && State != CncState.FeedHold)) _cycleSeconds = 0;
        State = state;
        return true;
    }

    /// <summary>經過一段時間，只有加工中才會前進</summary>
    public void Advance(double seconds)
    {
        if (State != CncState.Machining) return;
        var total = _cycleSeconds + seconds;
        _partCount += (int)(total / CycleLength);
        _cycleSeconds = total % CycleLength;
        _operationSeconds += seconds;
    }

    public static PlcDataType TypeOf(CncSignal signal) => signal switch
    {
        CncSignal.AutoOperation or CncSignal.CycleStart or CncSignal.FeedHold or CncSignal.ServoReady
            or CncSignal.Alarm or CncSignal.EmergencyStop => PlcDataType.Bool,
        CncSignal.RunStatus or CncSignal.ProgramName or CncSignal.AlarmMessage
            or CncSignal.ControllerMode or CncSignal.EmergencyStopStatus or CncSignal.Condition
            or CncSignal.AlarmType => PlcDataType.String,
        CncSignal.SpindleSpeed or CncSignal.AlarmNumber
            or CncSignal.ProgramStatus or CncSignal.ChannelStatus or CncSignal.ChannelAlarm => PlcDataType.Int16,
        CncSignal.ToolNumber or CncSignal.PartCount or CncSignal.CycleTime or CncSignal.OperationTime => PlcDataType.Int32,
        _ => PlcDataType.Real
    };

    /// <summary>目前的值，數值一律為 decimal（與其他點位相同）</summary>
    public object ValueOf(CncSignal signal)
    {
        var (segment, position) = Locate();
        var machining = State == CncState.Machining;
        var servoOff = State == CncState.EmergencyStop || ActiveAlarm is { ServoOff: true };
        var spinning = machining || State == CncState.FeedHold;
        var inCycle = spinning || (State == CncState.Alarm && _cycleSeconds > 0 && !servoOff);
        // 程式停在中途，尚未重置
        var interrupted = State == CncState.FeedHold || (State is CncState.Alarm or CncState.EmergencyStop && _cycleSeconds > 0);
        return signal switch
        {
            CncSignal.AutoOperation => inCycle,
            CncSignal.CycleStart => machining,
            CncSignal.FeedHold => State == CncState.FeedHold,
            CncSignal.ServoReady => !servoOff,
            CncSignal.Alarm => ActiveAlarm is not null,
            CncSignal.EmergencyStop => State != CncState.EmergencyStop,
            CncSignal.RunStatus => State switch
            {
                CncState.Machining => _profile.Active,
                CncState.FeedHold => _profile.FeedHold,
                CncState.EmergencyStop => _profile.EmergencyStop,
                _ => inCycle ? _profile.Stopped : _profile.Ready
            },
            CncSignal.ProgramName => _profile.ProgramName,
            CncSignal.ToolNumber => (decimal)segment.Tool,
            // 轉速與負載加上小幅波動，較接近實際讀值
            CncSignal.SpindleSpeed => spinning ? Round(segment.Spindle * Jitter(0.005), 0) : 0m,
            CncSignal.SpindleLoad => spinning && segment.Spindle > 0
                ? Round((machining && segment.Cutting ? segment.Load : 5) * Jitter(0.1), 1) : 0m,
            CncSignal.FeedRate => machining ? Round(segment.Feed, 0) : 0m,
            CncSignal.AbsoluteX => Round(position.X, 3),
            CncSignal.AbsoluteY => Round(position.Y, 3),
            CncSignal.AbsoluteZ => Round(position.Z, 3),
            CncSignal.MachineX => Round(position.X + WorkOffset.X, 3),
            CncSignal.MachineY => Round(position.Y + WorkOffset.Y, 3),
            CncSignal.MachineZ => Round(position.Z + WorkOffset.Z, 3),
            CncSignal.PartCount => (decimal)_partCount,
            CncSignal.CycleTime => (decimal)Math.Floor(_cycleSeconds),
            CncSignal.OperationTime => (decimal)Math.Floor(_operationSeconds),
            CncSignal.AlarmNumber => (decimal)(ActiveAlarm?.Number ?? 0),
            CncSignal.AlarmMessage => ActiveAlarm?.Message ?? "",
            CncSignal.ControllerMode => _profile.AutoMode,
            CncSignal.EmergencyStopStatus => State == CncState.EmergencyStop ? "TRIGGERED" : "ARMED",
            CncSignal.Condition => ActiveAlarm is null ? "NORMAL" : "FAULT",
            CncSignal.AlarmType => ActiveAlarm?.Type ?? "",
            CncSignal.ProgramStatus => machining ? 3m : interrupted ? 2m : 5m,
            CncSignal.ChannelStatus => machining ? 1m : interrupted ? 2m : 0m,
            CncSignal.ChannelAlarm => ActiveAlarm is null ? 0m : 2m,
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
