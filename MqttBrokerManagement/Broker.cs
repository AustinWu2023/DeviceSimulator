namespace MqttBrokerManagement;

/// <summary>MQTT 連線設定不符合規則（名稱、Host、Port、前綴、帳密）</summary>
public sealed class BrokerValidationException(string message) : ArgumentException(message);

/// <summary>
/// MQTT 連線（充血模型）：自己負責設定的驗證、正規化與密碼保留規則，
/// 外部只能透過方法修改，保證新增與編輯後的設定都合法。
/// 不是執行緒安全的，由 <see cref="MqttBrokerManager"/> 負責加鎖；
/// 需要比對其他連線的規則（名稱不可重複）也由 MqttBrokerManager 檢查。
/// 實際的網路連線由 <see cref="MqttBrokerConnection"/> 負責。
/// </summary>
public sealed class Broker
{
    public const int MaxNameLength = 50;
    public const int MaxHostLength = 255;
    public const int MaxUsernameLength = 255;

    /// <summary>系統預設連線（設定檔中的 MQTT）的 Id</summary>
    public static readonly Guid SystemId = Guid.Empty;

    private string? _password; // 不對外公開，只透過 ToDefinition 提供給存檔與連線使用

    private Broker(Guid id, DateTimeOffset createdAt)
    {
        Id = id;
        CreatedAt = createdAt;
    }

    public Guid Id { get; }
    public string Name { get; private set; } = "";
    public string Host { get; private set; } = "";
    public int Port { get; private set; }
    public string? Username { get; private set; }
    public bool UseTls { get; private set; }

    /// <summary>TLS 時不驗證伺服器憑證（自簽憑證用），只有 UseTls 時才可能為 true</summary>
    public bool AllowUntrustedCertificate { get; private set; }
    public string DefaultTopicPrefix { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; }

    public bool HasPassword => !string.IsNullOrEmpty(_password);

    /// <summary>系統預設連線由設定檔管理，不可編輯或刪除</summary>
    public bool IsSystem => Id == SystemId;

    // ---------- 建立 / 還原 / 存檔 ----------

    /// <summary>新增連線</summary>
    /// <exception cref="BrokerValidationException">設定不符合規則</exception>
    public static Broker Create(BrokerInput input, DateTimeOffset now)
    {
        EnsureValid(input);
        var broker = new Broker(Guid.NewGuid(), now);
        broker.Apply(input);
        return broker;
    }

    /// <summary>由設定檔（appsettings / 環境變數）建立系統預設連線，內容以設定檔為準，主機與 port 在啟動時檢查</summary>
    public static Broker FromSettings(MqttSettings s) => new(SystemId, default)
    {
        Name = "預設（設定檔）",
        Host = s.Host,
        Port = s.Port,
        Username = s.Username,
        _password = s.Password,
        UseTls = s.UseTls,
        AllowUntrustedCertificate = s.UseTls && s.AllowUntrustedCertificate,
        DefaultTopicPrefix = TopicPath.Normalize(s.BaseTopicPrefix)
    };

    /// <summary>從存檔還原</summary>
    public static Broker Restore(BrokerDefinition def) => new(def.Id, def.CreatedAt)
    {
        Name = def.Name,
        Host = def.Host,
        Port = def.Port,
        Username = def.Username,
        _password = def.Password,
        UseTls = def.UseTls,
        AllowUntrustedCertificate = def.UseTls && def.AllowUntrustedCertificate,
        DefaultTopicPrefix = def.DefaultTopicPrefix
    };

    /// <summary>轉成存檔格式（含密碼）</summary>
    public BrokerDefinition ToDefinition() => new()
    {
        Id = Id,
        Name = Name,
        Host = Host,
        Port = Port,
        Username = Username,
        Password = _password,
        UseTls = UseTls,
        AllowUntrustedCertificate = AllowUntrustedCertificate,
        DefaultTopicPrefix = DefaultTopicPrefix,
        CreatedAt = CreatedAt
    };

    // ---------- 設定 ----------

    /// <summary>修改設定。密碼為 null 代表維持原密碼；清空帳號時密碼一併清除</summary>
    /// <exception cref="BrokerValidationException">設定不符合規則</exception>
    /// <exception cref="InvalidOperationException">系統預設連線不可修改</exception>
    public void Reconfigure(BrokerInput input)
    {
        if (IsSystem) throw new InvalidOperationException("系統預設連線由設定檔管理，不可修改");
        EnsureValid(input);
        Apply(input);
    }

    /// <summary>檢查連線設定，回傳錯誤訊息；合法時回傳 null</summary>
    public static string? GetValidationError(BrokerInput input)
    {
        var name = NormalizeName(input.Name);
        var host = input.Host?.Trim() ?? "";
        if (name.Length == 0) return "請輸入連線名稱";
        if (name.Length > MaxNameLength) return $"連線名稱不可超過 {MaxNameLength} 個字";
        if (host.Length == 0) return "請輸入 Host";
        if (host.Length > MaxHostLength) return $"Host 不可超過 {MaxHostLength} 個字";
        if (host.Any(char.IsWhiteSpace) || host.Contains("://")) return "Host 只需填主機名稱或 IP，例：broker.example.com";
        if (input.Port is < 1 or > 65535) return "Port 需介於 1 到 65535";
        if (TopicPath.GetPrefixError(input.DefaultTopicPrefix, "預設 Topic 前綴") is { } prefixError) return prefixError;
        if (input.Username?.Trim().Length > MaxUsernameLength) return $"帳號不可超過 {MaxUsernameLength} 個字";
        if (string.IsNullOrWhiteSpace(input.Username) && !string.IsNullOrEmpty(input.Password))
            return "有密碼時請一併填寫帳號";
        return null;
    }

    /// <summary>名稱是否相同（忽略前後空白與大小寫）</summary>
    public bool HasSameName(string? name) =>
        string.Equals(Name, NormalizeName(name), StringComparison.OrdinalIgnoreCase);

    private void Apply(BrokerInput input)
    {
        Name = NormalizeName(input.Name);
        Host = input.Host!.Trim();
        Port = input.Port;
        Username = string.IsNullOrWhiteSpace(input.Username) ? null : input.Username.Trim();
        if (input.Password is not null) _password = input.Password.Length == 0 ? null : input.Password;
        if (Username is null) _password = null;
        UseTls = input.UseTls;
        AllowUntrustedCertificate = input.UseTls && input.AllowUntrustedCertificate;
        DefaultTopicPrefix = TopicPath.Normalize(input.DefaultTopicPrefix);
    }

    private static string NormalizeName(string? name) => name?.Trim() ?? "";

    private static void EnsureValid(BrokerInput input)
    {
        if (GetValidationError(input) is { } error) throw new BrokerValidationException(error);
    }
}
