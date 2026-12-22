namespace MqttBrokerManagement;

/// <summary>MQTT 連線設定的存檔位置，對應設定檔的 Storage 區段</summary>
public sealed class BrokerStorageOptions
{
    /// <summary>
    /// 使用者新增的 MQTT 連線設定檔路徑（含密碼明文，請放在受保護的 volume）
    /// </summary>
    public string BrokersFile { get; set; } = "data/brokers.json";
}
