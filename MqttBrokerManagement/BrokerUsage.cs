namespace MqttBrokerManagement;

/// <summary>由各模擬模組實作，回報有多少設備使用某個 MQTT 連線</summary>
public interface IBrokerUsage
{
    int CountByBroker(Guid brokerId);
}

/// <summary>加總所有模組的使用數，用來判斷 MQTT 連線能不能刪除</summary>
public sealed class BrokerUsage(IEnumerable<IBrokerUsage> modules)
{
    private readonly IBrokerUsage[] _modules = [.. modules];

    public int CountByBroker(Guid brokerId) => _modules.Sum(m => m.CountByBroker(brokerId));
}
