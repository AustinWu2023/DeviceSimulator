using ItriCncSimulator.Infrastructure.MqttMessageBuilder;
using ItriCncSimulator.Models;
using ItriCncSimulator.Simulation;

namespace SimulatorWeb.Endpoints.Devices;

/// <summary>新增設備</summary>
public sealed class CreateDeviceRequest
{
    /// <summary>設備名稱（留空則自動命名為 Mock-CNC-xx）</summary>
    public string? Name { get; set; }

    /// <summary>Topic 前綴（不帶此欄位則使用該 MQTT 連線的預設前綴；傳空字串代表不加前綴）</summary>
    public string? TopicPrefix { get; set; }

    /// <summary>MQTT 連線 Id（不帶則使用預設連線，Id 為 00000000-0000-0000-0000-000000000000）</summary>
    public Guid? BrokerId { get; set; }

    /// <summary>發送間隔（秒），不帶則使用預設間隔</summary>
    public double? IntervalSeconds { get; set; }
}

/// <summary>編輯設備，不帶的欄位維持原值</summary>
public sealed class UpdateDeviceRequest
{
    /// <summary>設備 Id（路由參數）</summary>
    public Guid Id { get; set; }

    /// <summary>設備名稱</summary>
    public string? Name { get; set; }

    /// <summary>Topic 前綴（傳空字串代表不加前綴）</summary>
    public string? TopicPrefix { get; set; }

    /// <summary>MQTT 連線 Id</summary>
    public Guid? BrokerId { get; set; }

    /// <summary>發送間隔（秒）</summary>
    public double? IntervalSeconds { get; set; }
}

/// <summary>只帶路由參數 Id 的請求</summary>
public sealed class DeviceIdRequest
{
    /// <summary>設備 Id（路由參數）</summary>
    public Guid Id { get; set; }
}

/// <summary>觸發警報</summary>
public sealed class RaiseAlarmRequest
{
    /// <summary>設備 Id（路由參數）</summary>
    public Guid Id { get; set; }

    /// <summary>警報碼，例：2001 DOOR OPEN；可用的警報碼見 API 文件</summary>
    public string? Code { get; set; }
}

/// <summary>模擬設備</summary>
/// <param name="Id">設備 Id</param>
/// <param name="Name">設備名稱</param>
/// <param name="TopicPrefix">Topic 前綴</param>
/// <param name="BaseTopic">設備的 Topic 根路徑（前綴 + 名稱）</param>
/// <param name="BrokerId">MQTT 連線 Id</param>
/// <param name="BrokerName">MQTT 連線名稱</param>
/// <param name="IntervalSeconds">發送間隔（秒）</param>
/// <param name="State">生產狀態：Idle 待機 / Running 生產中 / Paused 暫停中</param>
/// <param name="PartCount">目前的 PartCount</param>
/// <param name="PublishEnabled">是否發送資料（false 代表模擬機台關機 / 離線）</param>
/// <param name="ActiveAlarm">發生中的警報（沒有警報時為 null）</param>
/// <param name="LastPublishedAt">最近一次發送成功的時間</param>
/// <param name="LastError">最近一次發送的錯誤訊息（成功時為 null）</param>
/// <param name="LastMessages">最近一次發送的訊息內容</param>
public sealed record DeviceResponse(
    Guid Id,
    string Name,
    string TopicPrefix,
    string BaseTopic,
    Guid BrokerId,
    string BrokerName,
    double IntervalSeconds,
    ProductionState State,
    int PartCount,
    bool PublishEnabled,
    AlarmType? ActiveAlarm,
    DateTimeOffset? LastPublishedAt,
    string? LastError,
    IReadOnlyList<TopicMessage> LastMessages)
{
    public static DeviceResponse From(DeviceSnapshot d) => new(
        d.Id,
        d.Name,
        d.TopicPrefix,
        d.BaseTopic,
        d.BrokerId,
        d.BrokerName,
        d.IntervalMs / 1000.0,
        d.State,
        d.PartCount,
        d.PublishEnabled,
        d.ActiveAlarm,
        d.LastPublishedAt,
        d.LastError,
        d.LastData is null
            ? []
            : TopicMessageBuilder.BuildItriCncMessages(d.Name, d.LastData, d.TopicPrefix)
                .Select(m => new TopicMessage(m.topic, m.payload))
                .ToList());
}

/// <summary>一則 MQTT 訊息</summary>
/// <param name="Topic">Topic</param>
/// <param name="Payload">內容（JSON 值）</param>
public sealed record TopicMessage(string Topic, object Payload);
