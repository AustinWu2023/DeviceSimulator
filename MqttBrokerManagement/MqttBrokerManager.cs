using Microsoft.Extensions.Options;
using MQTTnet.Protocol;

namespace MqttBrokerManagement;

/// <summary>Web UI / API 新增或編輯 MQTT 連線時送進來的資料</summary>
/// <param name="Password">編輯時 null 代表維持原密碼</param>
/// <param name="AllowUntrustedCertificate">TLS 時不驗證伺服器憑證；未使用 TLS 時一律視為 false</param>
public sealed record BrokerInput(
    string? Name,
    string? Host,
    int Port,
    string? Username,
    string? Password,
    bool UseTls,
    string? DefaultTopicPrefix,
    bool AllowUntrustedCertificate = false);

/// <summary>MQTT 連線的設定與即時狀態（不含密碼）</summary>
public sealed record BrokerSnapshot(
    Guid Id,
    string Name,
    string Host,
    int Port,
    string? Username,
    bool HasPassword,
    bool UseTls,
    bool AllowUntrustedCertificate,
    string DefaultTopicPrefix,
    bool IsSystem,
    bool IsConnected,
    string? LastError,
    DateTimeOffset? ConnectedSince)
{
    public string Address => $"{Host}:{Port}";
}

/// <summary>新增 / 編輯 / 刪除的結果</summary>
public sealed record BrokerResult(BrokerSnapshot? Broker, string? Error = null, bool NotFound = false)
{
    public static BrokerResult Fail(string error) => new(null, error);
    public static BrokerResult Missing() => new(null, "找不到此 MQTT 連線，可能已被刪除", NotFound: true);
}

/// <summary>
/// 管理多個 MQTT 連線（協調者）：負責執行緒安全、存檔、每個連線的實際 Client，
/// 以及需要比對其他連線的規則（名稱不可重複）。單一連線的設定規則由 <see cref="Broker"/> 自己負責。
/// 設定檔（appsettings / 環境變數）中的 MQTT 是系統預設連線（Id = Guid.Empty），只能透過設定檔修改。
/// </summary>
public sealed class MqttBrokerManager : IAsyncDisposable
{
    public static readonly Guid DefaultBrokerId = Broker.SystemId;

    private readonly object _gate = new();
    private readonly Dictionary<Guid, MqttBrokerConnection> _connections = [];
    private readonly List<Broker> _userBrokers;
    private readonly Broker _systemBroker;
    private readonly HashSet<Guid> _removing = []; // 正在確認能否刪除的連線，期間不可再被選用
    private readonly string _clientIdPrefix;
    private readonly IDefinitionStore<BrokerDefinition> _store;
    private readonly PendingWrites<Broker> _writes;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<MqttBrokerManager> _logger;
    private readonly CancellationToken _appStopping;
    private bool _started;

    /// <summary>發送與連線的指標，由各模組的背景發送共用</summary>
    internal MqttMetrics Metrics { get; }

    public MqttBrokerManager(IOptions<MqttSettings> settings, IDefinitionStore<BrokerDefinition> store,
        IHostApplicationLifetime lifetime, ILoggerFactory loggerFactory)
    {
        _store = store;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<MqttBrokerManager>();
        _writes = new PendingWrites<Broker>(b => b.Id, _logger, "MQTT");
        _appStopping = lifetime.ApplicationStopping;

        _clientIdPrefix = settings.Value.ClientIdPrefix;
        _systemBroker = Broker.FromSettings(settings.Value);
        _userBrokers = [.. _store.Load().Select(Broker.Restore)];
        Metrics = new MqttMetrics(() => GetAll().Select(b => (b.Name, b.IsConnected)));
    }

    /// <summary>開始連線所有 MQTT（由 Worker 啟動時呼叫）</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
            foreach (var broker in AllBrokers()) Connect(broker);
        }
    }

    /// <summary>所有連線，系統預設連線排第一</summary>
    public IReadOnlyList<BrokerSnapshot> GetAll()
    {
        lock (_gate) return AllBrokers().Select(ToSnapshot).ToList();
    }

    public BrokerSnapshot? Get(Guid id)
    {
        lock (_gate) return Find(id) is { } d ? ToSnapshot(d) : null;
    }

    /// <summary>連線是否存在且可以使用（正在刪除的不可使用）</summary>
    public bool IsAvailable(Guid id)
    {
        lock (_gate) return Find(id) is not null && !_removing.Contains(id);
    }

    public bool IsConnected(Guid id)
    {
        lock (_gate) return _connections.TryGetValue(id, out var c) && c.IsConnected;
    }

    public string NameOf(Guid id)
    {
        lock (_gate) return Find(id)?.Name ?? "（已刪除）";
    }

    public BrokerResult Add(BrokerInput input)
    {
        lock (_gate)
        {
            if (FindRuleViolation(input, exceptId: null) is { } error) return BrokerResult.Fail(error);

            var broker = Broker.Create(input, DateTimeOffset.UtcNow);
            _userBrokers.Add(broker);
            Persist([broker]);
            if (_started) Connect(broker);
            _logger.LogInformation("[MQTT] 新增連線 {Name} mqtt://{Host}:{Port}", broker.Name, broker.Host, broker.Port);
            return new BrokerResult(ToSnapshot(broker));
        }
    }

    public BrokerResult Update(Guid id, BrokerInput input)
    {
        lock (_gate)
        {
            if (id == DefaultBrokerId) return BrokerResult.Fail("預設連線由設定檔管理，請修改 appsettings 或環境變數");
            var broker = _userBrokers.FirstOrDefault(b => b.Id == id);
            if (broker is null) return BrokerResult.Missing();
            if (FindRuleViolation(input, exceptId: id) is { } error) return BrokerResult.Fail(error);

            broker.Reconfigure(input);
            Persist([broker]);
            if (_started) Connect(broker); // 用新設定重新連線
            _logger.LogInformation("[MQTT] 更新連線 {Name} mqtt://{Host}:{Port}", broker.Name, broker.Host, broker.Port);
            return new BrokerResult(ToSnapshot(broker));
        }
    }

    /// <param name="usageCount">回傳使用此連線的設備、電流環、CNC 與 PLC 總數，大於 0 時不允許刪除</param>
    public BrokerResult Remove(Guid id, Func<Guid, int> usageCount)
    {
        if (id == DefaultBrokerId) return BrokerResult.Fail("預設連線由設定檔管理，無法刪除");

        // 先標記為刪除中，各模組就不能再選用這個連線，接著查到的使用數才不會漏算剛新增的設備
        lock (_gate)
        {
            if (_userBrokers.All(b => b.Id != id) || !_removing.Add(id)) return BrokerResult.Missing();
        }

        try
        {
            // 在鎖外查詢使用數，避免與各模組 Manager 的鎖互相等待
            var used = usageCount(id);
            if (used > 0) return BrokerResult.Fail($"還有 {used} 個設備、電流環、CNC 或 PLC 使用此連線，請先改用其他連線或刪除");

            lock (_gate)
            {
                var broker = _userBrokers.First(b => b.Id == id);
                var snapshot = ToSnapshot(broker);
                _userBrokers.Remove(broker);
                _writes.Delete(id, _store.Delete);
                Disconnect(id);
                _logger.LogInformation("[MQTT] 刪除連線 {Name}", broker.Name);
                return new BrokerResult(snapshot);
            }
        }
        finally
        {
            lock (_gate) _removing.Remove(id);
        }
    }

    public Task PublishAsync(Guid brokerId, string topic, object payload,
        MqttQualityOfServiceLevel qos = MqttQualityOfServiceLevel.AtMostOnce,
        bool retain = false,
        CancellationToken ct = default)
    {
        MqttBrokerConnection? connection;
        lock (_gate) _connections.TryGetValue(brokerId, out connection);
        if (connection is null) throw new InvalidOperationException("找不到 MQTT 連線");
        return connection.PublishAsync(topic, payload, qos, retain, ct);
    }

    private IEnumerable<Broker> AllBrokers() => _userBrokers.Prepend(_systemBroker);

    private Broker? Find(Guid id) =>
        id == DefaultBrokerId ? _systemBroker : _userBrokers.FirstOrDefault(b => b.Id == id);

    private void Connect(Broker broker)
    {
        Disconnect(broker.Id);
        var connection = new MqttBrokerConnection(broker.ToDefinition(), _clientIdPrefix,
            _loggerFactory.CreateLogger<MqttBrokerConnection>(), Metrics, _appStopping);
        _connections[broker.Id] = connection;
        connection.Start();
    }

    private void Disconnect(Guid id)
    {
        if (!_connections.Remove(id, out var old)) return;
        _ = old.DisposeAsync().AsTask(); // 背景斷線，不卡住呼叫端
    }

    /// <summary>連線本身的規則 + 需要比對其他連線的規則</summary>
    private string? FindRuleViolation(BrokerInput input, Guid? exceptId)
    {
        if (Broker.GetValidationError(input) is { } error) return error;
        if (AllBrokers().Any(b => b.Id != exceptId && b.HasSameName(input.Name)))
            return $"連線名稱「{input.Name?.Trim()}」已存在";
        return null;
    }

    private BrokerSnapshot ToSnapshot(Broker b)
    {
        _connections.TryGetValue(b.Id, out var c);
        return new BrokerSnapshot(
            b.Id, b.Name, b.Host, b.Port, b.Username,
            b.HasPassword,
            b.UseTls,
            b.AllowUntrustedCertificate,
            b.DefaultTopicPrefix,
            b.IsSystem,
            c?.IsConnected == true,
            c?.LastError,
            c?.ConnectedSince);
    }

    /// <summary>重試先前失敗的存檔，沒有失敗時不做任何事。由各模組存檔前呼叫</summary>
    internal void RetryUnsaved()
    {
        lock (_gate) Persist([]);
    }

    private void Persist(IEnumerable<Broker> changed) =>
        _writes.Save(changed, _userBrokers, items => _store.Save([.. items.Select(b => b.ToDefinition())]), _store.Delete);

    public async ValueTask DisposeAsync()
    {
        MqttBrokerConnection[] all;
        lock (_gate)
        {
            all = [.. _connections.Values];
            _connections.Clear();
        }
        foreach (var c in all) await c.DisposeAsync();
        Metrics.Dispose();
    }
}
