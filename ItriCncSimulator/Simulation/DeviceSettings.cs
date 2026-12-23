using MqttBrokerManagement;

namespace ItriCncSimulator.Simulation;

/// <summary>ITRI 設備的設定</summary>
/// <param name="Name">名稱，同時是 Topic 中的設備層級；新增時留空會自動命名</param>
public sealed record DeviceSettings(string Name, string TopicPrefix, Guid BrokerId, int IntervalMs)
    : ISourceSettings<DeviceSettings>
{
    /// <summary>設備的 Topic 根路徑（前綴 + 名稱）</summary>
    public string BaseTopic => TopicPath.Join(TopicPrefix, Name);

    string ISourceSettings<DeviceSettings>.Topic => BaseTopic;

    public DeviceSettings WithName(string name) => this with { Name = name };

    /// <summary>名稱去除前後空白，前綴去除前後空白與斜線</summary>
    public DeviceSettings Normalized() =>
        this with { Name = (Name ?? "").Trim(), TopicPrefix = TopicPath.Normalize(TopicPrefix) };
}
