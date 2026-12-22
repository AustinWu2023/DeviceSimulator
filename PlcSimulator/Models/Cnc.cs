namespace PlcSimulator.Models;

/// <summary>PLC 的類別，新增後不可變更</summary>
public enum PlcCategory
{
    /// <summary>通用：不限廠牌，不檢查位址格式</summary>
    Generic,

    /// <summary>FANUC：檢查 PMC 位址格式，點位可以連動內建的 CNC 加工循環</summary>
    Fanuc,

    /// <summary>Mazak：點位可以連動內建的 CNC 加工循環，範例點位使用 MTConnect 的名稱，不檢查位址格式</summary>
    Mazak,

    /// <summary>Siemens SINUMERIK（CNC）：點位可以連動內建的 CNC 加工循環，範例點位使用 NC 變數名稱，不檢查位址格式</summary>
    Sinumerik,

    /// <summary>Siemens SIMATIC S7（PLC）：檢查 S7 位址格式，例：M0.0、DB1.DBW2</summary>
    S7,

    /// <summary>三菱 M80 / M800（CNC）：點位可以連動內建的 CNC 加工循環，不檢查位址格式</summary>
    MitsubishiCnc,

    /// <summary>三菱 MELSEC（PLC）：檢查裝置格式，例：M0、X1A、D100、D100.F</summary>
    Melsec,

    /// <summary>歐姆龍 SYSMAC（PLC）：檢查位址格式，例：W0.00、D100</summary>
    Sysmac
}

/// <summary>CNC 的加工狀態</summary>
public enum CncState
{
    /// <summary>待機（重置狀態）：回到原點，主軸停止</summary>
    Idle,

    /// <summary>加工中：重複執行加工循環</summary>
    Machining,

    /// <summary>進給保持：各軸停在目前位置，主軸繼續旋轉</summary>
    FeedHold,

    /// <summary>警報：各軸停在目前位置，主軸停止</summary>
    Alarm,

    /// <summary>緊急停止：各軸停在目前位置，主軸與伺服停止</summary>
    EmergencyStop
}

/// <summary>可以連動的 CNC 資料，型別見 <see cref="PlcSimulator.Simulation.CncMachine.TypeOf"/></summary>
public enum CncSignal
{
    /// <summary>自動運轉中（OP）：進給保持與加工中發生警報時仍為 true，重置後才是 false</summary>
    AutoOperation,

    /// <summary>循環啟動中（STL）</summary>
    CycleStart,

    /// <summary>進給保持中（SPL）</summary>
    FeedHold,

    /// <summary>伺服準備完成（SA）</summary>
    ServoReady,

    /// <summary>警報中（AL）</summary>
    Alarm,

    /// <summary>緊急停止（*ESP），負邏輯：true 為正常</summary>
    EmergencyStop,

    /// <summary>運轉狀態文字，依廠牌不同，見 <see cref="PlcSimulator.Simulation.CncProfile"/></summary>
    RunStatus,

    /// <summary>加工程式名稱</summary>
    ProgramName,

    /// <summary>刀具編號</summary>
    ToolNumber,

    /// <summary>主軸實際轉速（rpm）</summary>
    SpindleSpeed,

    /// <summary>主軸負載（%）</summary>
    SpindleLoad,

    /// <summary>實際進給速度（mm/min）</summary>
    FeedRate,

    /// <summary>X 軸絕對座標（mm）</summary>
    AbsoluteX,

    /// <summary>Y 軸絕對座標（mm）</summary>
    AbsoluteY,

    /// <summary>Z 軸絕對座標（mm）</summary>
    AbsoluteZ,

    /// <summary>X 軸機械座標（mm）</summary>
    MachineX,

    /// <summary>Y 軸機械座標（mm）</summary>
    MachineY,

    /// <summary>Z 軸機械座標（mm）</summary>
    MachineZ,

    /// <summary>加工件數，每完成一個循環加 1</summary>
    PartCount,

    /// <summary>本次循環已加工的時間（秒）</summary>
    CycleTime,

    /// <summary>累計加工時間（秒）</summary>
    OperationTime,

    /// <summary>警報號碼，沒有警報時為 0</summary>
    AlarmNumber,

    /// <summary>警報訊息，沒有警報時為空字串</summary>
    AlarmMessage,

    /// <summary>運轉模式文字，例：MEM、AUTOMATIC</summary>
    ControllerMode,

    /// <summary>緊急停止文字（MTConnect）：ARMED 為正常、TRIGGERED 為緊急停止</summary>
    EmergencyStopStatus,

    /// <summary>警報狀態文字（MTConnect）：NORMAL、FAULT</summary>
    Condition,

    /// <summary>警報類別，例：SP、OT（FANUC）、A、C（Mazak）、NC（SINUMERIK）、M01、S03（三菱）；沒有警報時為空字串</summary>
    AlarmType,

    /// <summary>程式狀態代號（SINUMERIK progStatus）：2 停止、3 執行中、5 中止</summary>
    ProgramStatus,

    /// <summary>通道狀態代號（SINUMERIK chanStatus）：0 重置、1 執行中、2 中斷</summary>
    ChannelStatus,

    /// <summary>通道警報代號（SINUMERIK chanAlarm）：0 沒有警報、2 會停止加工的警報</summary>
    ChannelAlarm
}

/// <summary>CNC 狀態的存檔格式。新增欄位時要給預設值，讓舊的存檔仍能讀取</summary>
public sealed class CncDefinition
{
    public CncState State { get; set; } = CncState.Machining;

    /// <summary>目前循環已執行的秒數</summary>
    public double CycleSeconds { get; set; }

    /// <summary>累計加工秒數</summary>
    public double OperationSeconds { get; set; }

    public int PartCount { get; set; }

    /// <summary>發生中的警報代號，只有警報狀態才有</summary>
    public string? AlarmCode { get; set; }
}
