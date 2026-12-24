namespace MqttBrokerManagement;


public sealed class MqttSettings
{
    public const string Section = "MQTT";

    public string Host { get; init; } = "";
    public int Port { get; init; } = 1883;
    /// <summary>MQTT Client Id 的前綴，後面會加上隨機字串避免重複，所有連線共用</summary>
    public string ClientIdPrefix { get; init; } = "mock-";
    public string? Username { get; init; }
    public string? Password { get; init; }
    public bool UseTls { get; init; }
    /// <summary>TLS 時不驗證伺服器憑證（自簽憑證用）</summary>
    public bool AllowUntrustedCertificate { get; init; }
    public string BaseTopicPrefix { get; init; } = "";
}
