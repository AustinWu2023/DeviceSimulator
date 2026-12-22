namespace MqttBrokerManagement;

/// <summary>
/// MQTT 連線的存檔格式（JSON），只是資料載體，業務規則在 <see cref="Broker"/>。使用者新增的連線會寫入 JSON 檔保存；
/// 設定檔（appsettings / 環境變數）中的 MQTT 為系統預設連線，不寫入檔案。
/// </summary>
public sealed class BrokerDefinition
{
    public Guid Id { get; set; }

    /// <summary>顯示名稱，例：Dev Broker</summary>
    public string Name { get; set; } = "";

    public string Host { get; set; } = "";
    public int Port { get; set; } = 1883;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public bool UseTls { get; set; }

    /// <summary>TLS 時不驗證伺服器憑證（自簽憑證用），預設 false</summary>
    public bool AllowUntrustedCertificate { get; set; }

    /// <summary>新增設備選擇此連線時，預設帶入的 Topic 前綴</summary>
    public string DefaultTopicPrefix { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; }
}
