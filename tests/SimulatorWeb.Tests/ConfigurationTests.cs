using EnergyMeterSimulator;
using ItriCncSimulator;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MqttBrokerManagement;
using PlcSimulator;

namespace SimulatorWeb.Tests;

/// <summary>設定錯誤時在啟動時停止，並說明是哪一項</summary>
public sealed class ConfigurationTests
{
    [Fact]
    public void ValidSettings_Start() => Validate();

    [Theory]
    [InlineData("Worker:IntervalMs", "0", "Worker:IntervalMs")]
    [InlineData("CurrentLoop:IntervalMs", "999", "CurrentLoop:IntervalMs")]
    [InlineData("Plc:IntervalMs", "3600001", "Plc:IntervalMs")]
    [InlineData("MQTT:Host", "", "請輸入 Host")]
    [InlineData("MQTT:Host", "mqtt://broker", "Host 只需填主機名稱或 IP")]
    [InlineData("MQTT:Port", "0", "Port 需介於 1 到 65535")]
    [InlineData("MQTT:Port", "65536", "Port 需介於 1 到 65535")]
    public void InvalidSetting_StopsStartupWithReason(string key, string value, string reason)
    {
        var error = Assert.Throws<OptionsValidationException>(() => Validate((key, value)));
        Assert.Contains(reason, error.Message);
    }

    /// <summary>執行網站啟動時的設定檢查，不需要資料庫</summary>
    private static void Validate(params (string Key, string Value)[] changes)
    {
        var values = new Dictionary<string, string?> { ["MQTT:Host"] = "localhost" };
        foreach (var (key, value) in changes) values[key] = value;
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        using var services = new ServiceCollection()
            .AddMqttBrokerManagement(config)
            .AddItriCncSimulator(config)
            .AddEnergyMeterSimulator(config)
            .AddPlcSimulator(config)
            .BuildServiceProvider();
        services.GetRequiredService<IStartupValidator>().Validate();
    }
}
