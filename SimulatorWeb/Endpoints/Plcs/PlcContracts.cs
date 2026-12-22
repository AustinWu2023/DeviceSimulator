using MqttBrokerManagement;
using PlcSimulator.Models;
using PlcSimulator.Simulation;

namespace SimulatorWeb.Endpoints.Plcs;

/// <summary>PLC 可設定的欄位。新增時不帶則用預設值，編輯時不帶則維持原值</summary>
public abstract class PlcFields
{
    /// <summary>PLC 名稱，是 Topic 的最後一段（新增時留空則自動命名為 plc-xx）</summary>
    public string? Name { get; set; }

    /// <summary>類別：Generic 通用（預設）/ Fanuc / Mazak / Sinumerik / S7 / MitsubishiCnc / Melsec / Sysmac。新增後不可變更</summary>
    public PlcCategory? Category { get; set; }

    /// <summary>Topic 前綴（新增時不帶則由 MQTT 連線的預設前綴推算，例：factory/line1/plc）</summary>
    public string? TopicPrefix { get; set; }

    /// <summary>MQTT 連線 Id（新增時不帶則使用預設連線）</summary>
    public Guid? BrokerId { get; set; }

    /// <summary>發送間隔（秒），1～3600，點位的值也是每個間隔變化一次</summary>
    public double? IntervalSeconds { get; set; }

    /// <summary>所有點位，1～200 個；編輯時會整組取代（新增時不帶則使用該類別的範例點位）</summary>
    public List<PlcTagFields>? Tags { get; set; }

    internal PlcSettings ApplyTo(PlcSettings current) => new(
        Name ?? current.Name,
        TopicPrefix ?? current.TopicPrefix,
        BrokerId ?? current.BrokerId,
        IntervalSeconds is { } sec ? PublishInterval.FromSeconds(sec) : current.IntervalMs,
        Tags?.Select(t => t.ToTag()).ToList() ?? current.Tags,
        Category ?? current.Category);
}

/// <summary>一個點位的設定</summary>
public sealed class PlcTagFields
{
    /// <summary>點位名稱，同一台 PLC 內不可重複</summary>
    public string? Name { get; set; }

    /// <summary>位址，可省略；只是標示。FANUC 會檢查 PMC 位址格式，Bool 要指定位元，例：F0.7；S7 會檢查 S7 位址格式，例：DB1.DBW2；Melsec 與 Sysmac 會檢查各自的格式，例：D100、W0.00</summary>
    public string? Address { get; set; }

    /// <summary>型別：Bool / Int16 / Int32 / Real / String，預設 Int16。連動時由 signal 決定，不需要帶</summary>
    public PlcDataType DataType { get; set; } = PlcDataType.Int16;

    /// <summary>變化方式：Fixed 固定 / Increment 遞增 / Random 隨機 / Toggle 切換（僅 Bool）/ Linked 連動 CNC 資料（僅 FANUC、Mazak、SINUMERIK、三菱 M80 / M800），預設 Fixed</summary>
    public PlcTagMode Mode { get; set; } = PlcTagMode.Fixed;

    /// <summary>固定值或起始值，一律以字串表示，例："100"、"true"。不帶時 Bool 為 false、數值為 0（遞增時為下限）、String 為空字串</summary>
    public string? InitialValue { get; set; }

    /// <summary>下限，用於數值的 Increment 與 Random，預設 0</summary>
    public decimal Min { get; set; }

    /// <summary>上限，用於數值的 Increment 與 Random，預設 100</summary>
    public decimal Max { get; set; } = 100;

    /// <summary>遞增量，用於 Increment，可為負數，預設 1</summary>
    public decimal Step { get; set; } = 1;

    /// <summary>連動的 CNC 資料，mode 為 Linked 時必填，例：SpindleSpeed、AbsoluteX</summary>
    public CncSignal? Signal { get; set; }

    internal PlcTag ToTag() => new(Name ?? "", Address ?? "", DataType, Mode, InitialValue ?? DefaultValue, Min, Max, Step, Signal);

    private string DefaultValue => DataType switch
    {
        PlcDataType.Bool => "false",
        PlcDataType.String => "",
        _ => Mode == PlcTagMode.Increment ? PlcTagRules.Format(Min) : "0"
    };
}

/// <summary>新增 PLC</summary>
public sealed class CreatePlcRequest : PlcFields;

/// <summary>編輯 PLC，不帶的欄位維持原值</summary>
public sealed class UpdatePlcRequest : PlcFields
{
    /// <summary>PLC Id（路由參數）</summary>
    public Guid Id { get; set; }
}

/// <summary>切換 CNC 的加工狀態</summary>
public sealed class SetCncStateRequest
{
    /// <summary>PLC Id（路由參數）</summary>
    public Guid Id { get; set; }

    /// <summary>Idle 待機 / Machining 加工中 / FeedHold 進給保持 / Alarm 警報 / EmergencyStop 緊急停止</summary>
    public CncState? State { get; set; }

    /// <summary>要觸發的警報代號，只用於 Alarm，例：SP9001（FANUC）、41（Mazak）、25201（SINUMERIK）、M01 0007（三菱）。不帶時使用第一種</summary>
    public string? AlarmCode { get; set; }
}

/// <summary>只帶路由參數 Id 的請求</summary>
public sealed class PlcIdRequest
{
    /// <summary>PLC Id（路由參數）</summary>
    public Guid Id { get; set; }
}

/// <summary>PLC</summary>
/// <param name="Id">PLC Id</param>
/// <param name="Name">名稱</param>
/// <param name="Category">類別</param>
/// <param name="TopicPrefix">Topic 前綴</param>
/// <param name="Topic">發送的 Topic（前綴 + 名稱）</param>
/// <param name="BrokerId">MQTT 連線 Id</param>
/// <param name="BrokerName">MQTT 連線名稱</param>
/// <param name="IntervalSeconds">發送間隔（秒）</param>
/// <param name="Tags">點位設定</param>
/// <param name="Running">true 為 RUN，false 為 STOP（點位的值不再變化）</param>
/// <param name="CncState">CNC 的加工狀態，通用類別為 null</param>
/// <param name="ActiveAlarm">發生中的警報（沒有警報或通用類別時為 null）</param>
/// <param name="PublishEnabled">是否發送資料（false 代表模擬通訊中斷）</param>
/// <param name="Values">所有點位目前的值</param>
/// <param name="LastPublishedAt">最近一次發送成功的時間</param>
/// <param name="LastError">最近一次發送的錯誤訊息（成功時為 null）</param>
/// <param name="LastMessage">最近一次發送的訊息內容</param>
public sealed record PlcResponse(
    Guid Id,
    string Name,
    PlcCategory Category,
    string TopicPrefix,
    string Topic,
    Guid BrokerId,
    string BrokerName,
    double IntervalSeconds,
    IReadOnlyList<PlcTag> Tags,
    bool Running,
    CncState? CncState,
    CncAlarm? ActiveAlarm,
    bool PublishEnabled,
    IReadOnlyList<PlcTagValue> Values,
    DateTimeOffset? LastPublishedAt,
    string? LastError,
    PlcPayload? LastMessage)
{
    public static PlcResponse From(PlcSnapshot p) => new(
        p.Id, p.Settings.Name, p.Settings.Category, p.Settings.TopicPrefix, p.Settings.Topic, p.Settings.BrokerId, p.BrokerName,
        PublishInterval.ToSeconds(p.Settings.IntervalMs), p.Settings.Tags, p.Running, p.CncState, p.ActiveAlarm, p.PublishEnabled, p.Values,
        p.LastPublishedAt, p.LastError, p.LastData);
}
