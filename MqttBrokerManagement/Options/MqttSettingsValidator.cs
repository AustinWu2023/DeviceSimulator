using Microsoft.Extensions.Options;

namespace MqttBrokerManagement;

/// <summary>啟動時檢查預設連線的主機與 port，規則和畫面上新增的連線相同</summary>
internal sealed class MqttSettingsValidator : IValidateOptions<MqttSettings>
{
    public ValidateOptionsResult Validate(string? name, MqttSettings options) =>
        Broker.GetValidationError(new BrokerInput("預設", options.Host, options.Port, null, null, false, "")) is { } error
            ? ValidateOptionsResult.Fail($"設定 {MqttSettings.Section} 不正確：{error}")
            : ValidateOptionsResult.Success;
}
