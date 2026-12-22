using Microsoft.Extensions.Options;

namespace MqttBrokerManagement;

public interface IBrokerStore
{
    IReadOnlyList<BrokerDefinition> Load();
    void Save(IEnumerable<BrokerDefinition> brokers);
}

public sealed class JsonFileBrokerStore(IOptions<BrokerStorageOptions> options, IHostEnvironment env,
    ILogger<JsonFileBrokerStore> logger) : IBrokerStore
{
    private readonly JsonListFile<BrokerDefinition> _file =
        new(JsonListFile.Resolve(env, options.Value.BrokersFile), "MQTT 連線", logger);

    public IReadOnlyList<BrokerDefinition> Load() => _file.Load();
    public void Save(IEnumerable<BrokerDefinition> brokers) => _file.Save(brokers);
}
