using MqttBrokerManagement;

namespace DeviceSimulator.Persistence.Entities;

/// <summary>使用者新增的 MQTT 連線，密碼只以加密後的內容存在</summary>
public sealed class MqttBrokerEntity : BaseEntity
{
    private MqttBrokerEntity() { }
    private MqttBrokerEntity(Guid id, DateTimeOffset createdAt) : base(id, createdAt) { }

    public string Name { get; private set; } = "";

    /// <summary>小寫的名稱，由資料庫自動產生</summary>
    public string NameKey { get; private set; } = "";
    public string Host { get; private set; } = "";
    public int Port { get; private set; }
    public string? Username { get; private set; }
    public string? PasswordEncrypted { get; private set; }
    public bool UseTls { get; private set; }
    public bool AllowUntrustedCertificate { get; private set; }
    public string DefaultTopicPrefix { get; private set; } = "";

    public static MqttBrokerEntity Create(BrokerDefinition d, PasswordProtector protector)
    {
        var entity = new MqttBrokerEntity(d.Id, d.CreatedAt);
        entity.Update(d, protector);
        return entity;
    }

    public void Update(BrokerDefinition d, PasswordProtector protector)
    {
        Name = d.Name;
        Host = d.Host;
        Port = d.Port;
        Username = d.Username;
        UseTls = d.UseTls;
        AllowUntrustedCertificate = d.AllowUntrustedCertificate;
        DefaultTopicPrefix = d.DefaultTopicPrefix;

        // 每次加密的結果都不同，密碼沒變時保留原本的內容
        if (string.IsNullOrEmpty(d.Password)) PasswordEncrypted = null;
        else if (protector.Unprotect(PasswordEncrypted) != d.Password) PasswordEncrypted = protector.Protect(d.Password);
    }

    public BrokerDefinition ToDefinition(PasswordProtector protector) => new()
    {
        Id = Id,
        Name = Name,
        Host = Host,
        Port = Port,
        Username = Username,
        Password = protector.Unprotect(PasswordEncrypted),
        UseTls = UseTls,
        AllowUntrustedCertificate = AllowUntrustedCertificate,
        DefaultTopicPrefix = DefaultTopicPrefix,
        CreatedAt = CreatedAt
    };
}
