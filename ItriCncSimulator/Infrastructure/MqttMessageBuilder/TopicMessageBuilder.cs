using ItriCncSimulator.Models;

namespace ItriCncSimulator.Infrastructure.MqttMessageBuilder;

public class TopicMessageBuilder
{
    /// <summary>
    /// 將一台設備要送的所有訊息整合在一起，避免重複樣板碼。
    /// </summary>
    public static IEnumerable<(string topic, object payload)> BuildItriCncMessages(
        string deviceName,
        ItriCnc data,
        string? rootPrefix = null) // 想加總前綴可帶，例如 factory/line1/FakeCNC
    {
        string Base(string tail)
            => string.IsNullOrWhiteSpace(rootPrefix) ? tail : $"{rootPrefix}/{tail}";

        // IsConnected（根節點）
        yield return (Base($"{deviceName}/IsConnected"), data.IsConnected);

        // Controller 欄位轉成全小寫當 Topic 末段；AlarmHistory 屬於紀錄，多一層 log
        var c = data.Controller;

        foreach (var (path, value) in new (string Path, object Value)[]
                 {
                     (ToTopicName(nameof(c.OperatingMode)),   c.OperatingMode),
                     (ToTopicName(nameof(c.OperatingStatus)), c.OperatingStatus),
                     (ToTopicName(nameof(c.PartCount)),       c.PartCount),
                     (ToTopicName(nameof(c.OperationTime)),   c.OperationTime),
                     (ToTopicName(nameof(c.CycleTime)),       c.CycleTime),
                     (ToTopicName(nameof(c.Runtime)),         c.Runtime),
                     (ToTopicName(nameof(c.AlarmStatus)),     c.AlarmStatus),
                     ($"log/{ToTopicName(nameof(c.AlarmHistory))}", c.AlarmHistory),
                     (ToTopicName(nameof(c.Program)),         c.Program),
                     (ToTopicName(nameof(c.CurrentBlock)),    c.CurrentBlock),
                 })
        {
            yield return (Base($"{deviceName}/controller/{path}"), value);
        }
    }

    /// <summary>一台設備會發送的所有 Topic，用來檢查是否與其他設備重複</summary>
    public static IEnumerable<string> TopicsOf(string deviceName, string? rootPrefix) =>
        BuildItriCncMessages(deviceName, new ItriCnc { Controller = new() }, rootPrefix).Select(m => m.topic);

    /// <summary>
    /// 全小寫是 ITRI 設備實際送出的 Topic 格式（例：alarmstatus），不套用本專案的命名規範。
    /// MQTT Topic 會區分大小寫，改成駝峰（alarmStatus）下游會收不到。
    /// </summary>
    private static string ToTopicName(string propertyName) => propertyName.ToLowerInvariant();
}
