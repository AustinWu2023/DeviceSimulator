using EnergyMeterSimulator.Models;
using EnergyMeterSimulator.Options;
using Microsoft.Extensions.Options;
using MqttBrokerManagement;

namespace EnergyMeterSimulator.Persistence;

public interface IEnergyMeterStore
{
    IReadOnlyList<EnergyMeterDefinition> Load();
    void Save(IEnumerable<EnergyMeterDefinition> meters);
}

/// <summary>所有電流環存在同一個 JSON 檔。不是執行緒安全的，由 EnergyMeterManager 負責加鎖</summary>
public sealed class JsonFileEnergyMeterStore(
    IOptions<EnergyMeterStorageOptions> options, IHostEnvironment env, ILogger<JsonFileEnergyMeterStore> logger)
    : IEnergyMeterStore
{
    private readonly JsonListFile<EnergyMeterDefinition> _file =
        new(JsonListFile.Resolve(env, options.Value.CurrentLoopsFile), "電流環", logger);

    public IReadOnlyList<EnergyMeterDefinition> Load() => _file.Load();

    public void Save(IEnumerable<EnergyMeterDefinition> meters) => _file.Save(meters);
}
