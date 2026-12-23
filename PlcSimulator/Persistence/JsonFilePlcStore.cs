using Microsoft.Extensions.Options;
using MqttBrokerManagement;
using PlcSimulator.Models;
using PlcSimulator.Options;

namespace PlcSimulator.Persistence;

public interface IPlcStore
{
    IReadOnlyList<PlcDefinition> Load();
    void Save(IEnumerable<PlcDefinition> plcs);

    /// <summary>備份目前的存檔，回傳備份的路徑</summary>
    string Backup();
}

/// <summary>所有 PLC 存在同一個 JSON 檔。不是執行緒安全的，由 PlcManager 負責加鎖</summary>
public sealed class JsonFilePlcStore(
    IOptions<PlcStorageOptions> options, IHostEnvironment env, ILogger<JsonFilePlcStore> logger) : IPlcStore
{
    private readonly JsonListFile<PlcDefinition> _file =
        new(JsonListFile.Resolve(env, options.Value.PlcsFile), "PLC", logger);

    public IReadOnlyList<PlcDefinition> Load() => _file.Load();

    public void Save(IEnumerable<PlcDefinition> plcs) => _file.Save(plcs);

    public string Backup() => _file.Backup();
}
