using PlcSimulator.Models;

namespace PlcSimulator.Simulation;

/// <summary>
/// 各 CNC 廠牌的差異：狀態文字、警報、程式名稱與範例點位。加工循環共用 <see cref="CncMachine"/>。
/// 新增廠牌時加一個 <see cref="PlcCategory"/> 與這裡的設定。
/// </summary>
public sealed record CncProfile
{
    /// <summary>可以連動 CNC 資料的類別，用於錯誤訊息</summary>
    public const string SupportedNames = "FANUC、Mazak 與 SINUMERIK";

    public required string ProgramName { get; init; }

    /// <summary>可以觸發的警報，第一個是預設值</summary>
    public required IReadOnlyList<CncAlarm> Alarms { get; init; }

    /// <summary>緊急停止時同時發生的警報，沒有則為 null</summary>
    public CncAlarm? EmergencyStopAlarm { get; init; }

    /// <summary>自動運轉模式的文字</summary>
    public required string AutoMode { get; init; }

    // 運轉狀態的文字
    public required string Active { get; init; }
    public required string FeedHold { get; init; }

    /// <summary>加工中發生警報而停止</summary>
    public required string Stopped { get; init; }
    public required string EmergencyStop { get; init; }

    /// <summary>待機（重置狀態）</summary>
    public required string Ready { get; init; }

    /// <summary>新增時的範例點位，前 8 個會顯示在戰情看板</summary>
    public required IReadOnlyList<PlcTag> Tags { get; init; }

    public CncAlarm? FindAlarm(string? code) =>
        Alarms.FirstOrDefault(a => string.Equals(a.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>不是 CNC 的類別回傳 null</summary>
    public static CncProfile? Of(PlcCategory category) => category switch
    {
        PlcCategory.Fanuc => Fanuc,
        PlcCategory.Mazak => Mazak,
        PlcCategory.Sinumerik => Sinumerik,
        _ => null
    };

    /// <summary>狀態文字與 CNC 畫面相同；座標等 PMC 沒有對應位址的資料，位址留空。
    /// 警報取自 0i-D 的警報表（第三方整理，尚未與原廠手冊核對），號碼與訊息因機型而異</summary>
    private static readonly CncProfile Fanuc = new()
    {
        ProgramName = "O1001",
        Alarms =
        [
            Alarm("SP", 9001, "SSPA:01 MOTOR OVERHEAT"),
            Alarm("OT", 500, "+ OVERTRAVEL (SOFT 1)"),
            Alarm("OT", 506, "+ OVER TRAVEL ( HARD )"),
            Alarm("PS", 10, "IMPROPER G-CODE"),
            Alarm("SV", 401, "IMPROPER V_READY OFF")
        ],
        AutoMode = "MEM",
        Active = "STRT",
        FeedHold = "HOLD",
        Stopped = "STOP",
        EmergencyStop = "EMG",
        Ready = "****",
        Tags =
        [
            Linked("RunStatus", CncSignal.RunStatus),
            Linked("SpindleSpeed", CncSignal.SpindleSpeed, "F40"),
            Linked("SpindleLoad", CncSignal.SpindleLoad),
            Linked("FeedRate", CncSignal.FeedRate),
            Linked("AbsoluteX", CncSignal.AbsoluteX),
            Linked("AbsoluteY", CncSignal.AbsoluteY),
            Linked("AbsoluteZ", CncSignal.AbsoluteZ),
            Linked("PartCount", CncSignal.PartCount, "D100"),
            Linked("MachineX", CncSignal.MachineX),
            Linked("MachineY", CncSignal.MachineY),
            Linked("MachineZ", CncSignal.MachineZ),
            Linked("ProgramName", CncSignal.ProgramName),
            Linked("ToolNumber", CncSignal.ToolNumber, "F26"),
            Linked("CycleTime", CncSignal.CycleTime),
            Linked("OperationTime", CncSignal.OperationTime),
            Linked("AutoOperation", CncSignal.AutoOperation, "F0.7"),
            Linked("CycleStart", CncSignal.CycleStart, "F0.5"),
            Linked("FeedHold", CncSignal.FeedHold, "F0.4"),
            Linked("ServoReady", CncSignal.ServoReady, "F0.6"),
            Linked("Alarm", CncSignal.Alarm, "F1.0"),
            Linked("EmergencyStop", CncSignal.EmergencyStop, "G8.4"),
            Linked("AlarmType", CncSignal.AlarmType),
            Linked("AlarmNumber", CncSignal.AlarmNumber),
            Linked("AlarmMessage", CncSignal.AlarmMessage)
        ]
    };

    /// <summary>
    /// 點位名稱取自 Mazak MTConnect 示範站（mtconnect.mazakcorp.com），狀態文字為 MTConnect 標準的值。
    /// 注意 Xabs 是機械座標、Xpos 是工件座標。alarm_number 與 alarm_message 為自訂名稱。
    /// 警報取自原廠手冊 H740HA0030E（MAZATROL MATRIX，2006 年），類別 A 操作、B 程式或刀具資料、C 伺服。
    /// 200～399 為各機台的 PLC 警報，不在該表內
    /// </summary>
    private static readonly CncProfile Mazak = new()
    {
        ProgramName = "1001",
        Alarms =
        [
            new("41", 41, "C", "SPINDLE MALFUNCTION 1"),
            new("101", 101, "A", "SOFT LIMIT"),
            new("113", 113, "A", "OVER TRAVEL"),
            new("808", 808, "B", "MIS-SET G CODE")
        ],
        EmergencyStopAlarm = new("3", 3, "A", "EMERGENCY STOP"),
        AutoMode = "AUTOMATIC",
        Active = "ACTIVE",
        FeedHold = "FEED_HOLD",
        Stopped = "STOPPED",
        EmergencyStop = "STOPPED",
        Ready = "READY",
        Tags =
        [
            Linked("execution", CncSignal.RunStatus),
            Linked("Srpm", CncSignal.SpindleSpeed),
            Linked("Sload", CncSignal.SpindleLoad),
            Linked("Fact", CncSignal.FeedRate),
            Linked("Xpos", CncSignal.AbsoluteX),
            Linked("Ypos", CncSignal.AbsoluteY),
            Linked("Zpos", CncSignal.AbsoluteZ),
            Linked("PartCountAct", CncSignal.PartCount),
            Linked("Xabs", CncSignal.MachineX),
            Linked("Yabs", CncSignal.MachineY),
            Linked("Zabs", CncSignal.MachineZ),
            Linked("mode", CncSignal.ControllerMode),
            Linked("program", CncSignal.ProgramName),
            Linked("Tool_number", CncSignal.ToolNumber),
            Linked("auto_time", CncSignal.OperationTime),
            Linked("estop", CncSignal.EmergencyStopStatus),
            Linked("logic_cond", CncSignal.Condition),
            Linked("alarm_number", CncSignal.AlarmNumber),
            Linked("alarm_message", CncSignal.AlarmMessage),
            new("avail", "", PlcDataType.String, InitialValue: "AVAILABLE")
        ]
    };

    /// <summary>
    /// 點位名稱與狀態值取自原廠手冊 A5E40870419B（SINUMERIK 840D sl NC 變數，06/2019），警報取自 840D sl 警報手冊（07/2021）。
    /// actToolEdgeCenterPos 是工件座標、actToolBasePos 是機械座標，[1]～[3] 為 X、Y、Z 軸。
    /// 警報號碼是 textIndex；alarmNo 是開機後第幾個警報，不是號碼。alarmText 為自訂名稱。
    /// 警報訊息中的通道、單節與軸名稱（手冊的 %1～%4）填入範例值
    /// </summary>
    private static readonly CncProfile Sinumerik = new()
    {
        ProgramName = "PART_1001.MPF",
        Alarms =
        [
            new("25201", 25201, "NC", "Axis SP1 drive fault"),
            new("10620", 10620, "NC", "Channel 1: Block N120 axis X at software limit switch +"),
            new("21614", 21614, "NC", "Channel 1: Axis X hardware limit switch +"),
            new("12080", 12080, "NC", "Channel 1: Block N120 syntax error in text G991")
        ],
        EmergencyStopAlarm = new("3000", 3000, "NC", "Emergency stop"),
        AutoMode = "AUTO",
        Active = "in progress",
        FeedHold = "stopped",
        Stopped = "stopped",
        EmergencyStop = "stopped",
        Ready = "aborted",
        Tags =
        [
            Linked("progStatus", CncSignal.ProgramStatus),
            Linked("actSpeed", CncSignal.SpindleSpeed),
            Linked("driveLoad", CncSignal.SpindleLoad),
            Linked("actFeedRateIpo", CncSignal.FeedRate),
            Linked("actToolEdgeCenterPos[1]", CncSignal.AbsoluteX),
            Linked("actToolEdgeCenterPos[2]", CncSignal.AbsoluteY),
            Linked("actToolEdgeCenterPos[3]", CncSignal.AbsoluteZ),
            Linked("actParts", CncSignal.PartCount),
            Linked("actToolBasePos[1]", CncSignal.MachineX),
            Linked("actToolBasePos[2]", CncSignal.MachineY),
            Linked("actToolBasePos[3]", CncSignal.MachineZ),
            Linked("chanStatus", CncSignal.ChannelStatus),
            new("opMode", "", PlcDataType.Int16, InitialValue: "2"), // 0 JOG、1 MDI、2 AUTO
            Linked("progName", CncSignal.ProgramName),
            Linked("actTNumber", CncSignal.ToolNumber),
            Linked("cycleTime", CncSignal.CycleTime),
            Linked("operatingTime", CncSignal.OperationTime),
            Linked("chanAlarm", CncSignal.ChannelAlarm),
            Linked("textIndex", CncSignal.AlarmNumber),
            Linked("alarmText", CncSignal.AlarmMessage)
        ]
    };

    /// <summary>FANUC 的代號為類別加 4 位數號碼，例：OT0500</summary>
    private static CncAlarm Alarm(string type, int number, string message) => new($"{type}{number:D4}", number, type, message);

    private static PlcTag Linked(string name, CncSignal signal, string address = "") =>
        new(name, address, CncMachine.TypeOf(signal), PlcTagMode.Linked, Signal: signal);
}
