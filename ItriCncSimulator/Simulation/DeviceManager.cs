using MqttBrokerManagement;
using ItriCncSimulator.Infrastructure.MqttMessageBuilder;
using ItriCncSimulator.Models;
using ItriCncSimulator.Persistence;

namespace ItriCncSimulator.Simulation;

/// <summary>提供給 Web UI 顯示的設備快照</summary>
public sealed record DeviceSnapshot(
    Guid Id,
    string Name,
    string TopicPrefix,
    string BaseTopic,
    Guid BrokerId,
    string BrokerName,
    int IntervalMs,
    ProductionState State,
    int PartCount,
    ItriCnc? LastData,
    DateTimeOffset? LastPublishedAt,
    string? LastError,
    bool PublishEnabled,
    AlarmType? ActiveAlarm);

/// <summary>新增 / 編輯的結果：成功時 Device 有值；失敗時 Error 為錯誤訊息</summary>
public sealed record DeviceResult(DeviceSnapshot? Device, string? Error = null, bool NotFound = false)
{
    public static DeviceResult Fail(string error) => new(null, error);
    public static DeviceResult Missing() => new(null, "找不到此設備，可能已被刪除", NotFound: true);
}

/// <summary>Worker 要發送的一筆設備資料</summary>
public sealed record ItriPublishJob(Guid SourceId, Guid BrokerId, string Name, string TopicPrefix, ItriCnc Data)
    : PublishJob(SourceId, BrokerId, TopicPath.Join(TopicPrefix, Name))
{
    /// <summary>一台設備每次發送 11 個 Topic（IsConnected + 10 個 controller 欄位）</summary>
    public override IEnumerable<(string Topic, object Payload)> GetMessages() =>
        TopicMessageBuilder.BuildItriCncMessages(Name, Data, TopicPrefix);
}

/// <summary>
/// 管理所有模擬設備（協調者）：負責執行緒安全、存檔、排程，
/// 以及需要比對其他設備的規則（同一個 MQTT 連線內 Topic 不可重複）。
/// 單台設備的狀態機與資料產生由 <see cref="Device"/> 自己負責。
/// </summary>
public sealed class DeviceManager : IBrokerUsage
{
    // PartCount 與累計時間只存在記憶體中，定期寫回檔案，避免異常關閉時遺失太多
    private static readonly TimeSpan CheckpointInterval = TimeSpan.FromSeconds(30);

    /// <summary>設備種類，用於 Topic 重複的錯誤訊息</summary>
    private const string Kind = " ITRI 設備";

    private readonly object _gate = new();
    private readonly List<Device> _devices = [];
    private readonly IDeviceStore _store;
    private readonly MqttBrokerManager _brokers;
    private readonly TopicRegistry _topics;
    private readonly IMachineSignals _signals;
    private readonly TimeProvider _time;
    private readonly ILogger<DeviceManager> _logger;
    private DateTimeOffset _lastCheckpoint;

    public DeviceManager(IDeviceStore store, MqttBrokerManager brokers, TopicRegistry topics, IMachineSignals signals, TimeProvider time,
        ILogger<DeviceManager> logger)
    {
        _store = store;
        _brokers = brokers;
        _topics = topics;
        _signals = signals;
        _time = time;
        _logger = logger;

        var now = _time.GetUtcNow();
        _lastCheckpoint = now;
        _devices.AddRange(_store.Load().Select(def => Device.Restore(def, _signals, now)));
        foreach (var d in _devices) RestoreTopics(d.Id, d.Settings);
    }

    public IReadOnlyList<DeviceSnapshot> GetAll()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            return _devices.Select(d => ToSnapshot(d, now)).ToList();
        }
    }

    public DeviceSnapshot? Get(Guid id)
    {
        lock (_gate)
        {
            var d = Find(id);
            return d is null ? null : ToSnapshot(d, _time.GetUtcNow());
        }
    }

    /// <summary>使用某個 MQTT 連線的設備數</summary>
    public int CountByBroker(Guid brokerId)
    {
        lock (_gate) return _devices.Count(d => d.Settings.BrokerId == brokerId);
    }

    /// <summary>新增設備，名稱留空時自動命名為 Mock-CNC-xx</summary>
    public DeviceResult Add(DeviceSettings settings)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(settings.Name)) settings = settings with { Name = NextDefaultName(settings) };
            if (FindRuleViolation(settings, exceptId: null) is { } error) return DeviceResult.Fail(error);

            var now = _time.GetUtcNow();
            var device = Device.Create(settings, _signals, now);
            if (ClaimTopics(device.Id, device.Settings) is { } conflict) return DeviceResult.Fail(conflict);
            _devices.Add(device);
            Persist(device, now);
            _logger.LogInformation("[Device] 新增 {Topic}", device.Settings.BaseTopic);
            return new DeviceResult(ToSnapshot(device, now));
        }
    }

    /// <summary>編輯設備名稱、Topic 前綴、MQTT 連線與發送間隔</summary>
    public DeviceResult Update(Guid id, DeviceSettings settings)
    {
        lock (_gate)
        {
            var d = Find(id);
            if (d is null) return DeviceResult.Missing();
            if (FindRuleViolation(settings, exceptId: id) is { } error) return DeviceResult.Fail(error);

            var now = _time.GetUtcNow();
            if (ClaimTopics(id, settings.Normalized()) is { } conflict) return DeviceResult.Fail(conflict);
            d.Reconfigure(settings, now);
            Persist(d, now);
            _logger.LogInformation("[Device] 更新 {Topic}", d.Settings.BaseTopic);
            return new DeviceResult(ToSnapshot(d, now));
        }
    }

    /// <summary>刪除設備，找不到時回傳 false</summary>
    public bool Remove(Guid id)
    {
        lock (_gate)
        {
            var d = Find(id);
            if (d is null) return false;
            _devices.Remove(d);
            _topics.Release(id);
            try
            {
                _store.Delete(id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Device] 刪除 {Topic} 的存檔失敗，重啟後可能會再出現", d.Settings.BaseTopic);
            }
            _logger.LogInformation("[Device] 刪除 {Topic}", d.Settings.BaseTopic);
            return true;
        }
    }

    // 生產控制與發送開關：找不到設備時回傳 null；狀態不允許的操作不做任何事，回傳目前狀態

    /// <summary>開始生產：每個發送間隔 PartCount +1</summary>
    public DeviceSnapshot? StartProduction(Guid id) => ApplyAndSave(id, (d, now) => d.StartProduction(now));

    /// <summary>暫停生產：PartCount 停止累加，保留目前數值</summary>
    public DeviceSnapshot? PauseProduction(Guid id) => ApplyAndSave(id, (d, now) => d.PauseProduction(now));

    /// <summary>生產結束：PartCount 歸零</summary>
    public DeviceSnapshot? FinishProduction(Guid id) => ApplyAndSave(id, (d, now) => d.FinishProduction(now));

    /// <summary>觸發警報，不影響生產狀態</summary>
    public DeviceSnapshot? RaiseAlarm(Guid id, AlarmType alarm) => ApplyAndSave(id, (d, now) => d.RaiseAlarm(alarm, now));

    /// <summary>解除警報</summary>
    public DeviceSnapshot? ClearAlarm(Guid id) => ApplyAndSave(id, (d, now) => d.ClearAlarm(now));

    /// <summary>機台開機（開啟發送）</summary>
    public DeviceSnapshot? PowerOn(Guid id) => ApplyAndSave(id, (d, now) => d.PowerOn(now));

    /// <summary>機台關機（停止發送），生產中會先暫停</summary>
    public DeviceSnapshot? PowerOff(Guid id) => ApplyAndSave(id, (d, now) => d.PowerOff(now));

    /// <summary>取出到了發送時間的設備，並產生這次要發送的資料</summary>
    public IReadOnlyList<ItriPublishJob> TakeDueMessages(DateTimeOffset now)
    {
        lock (_gate)
        {
            var jobs = new List<ItriPublishJob>();
            foreach (var d in _devices)
            {
                if (d.TakeDueMessage(now) is { } data)
                    jobs.Add(new ItriPublishJob(d.Id, d.Settings.BrokerId, d.Settings.Name, d.Settings.TopicPrefix, data));
            }
            return jobs;
        }
    }

    /// <summary>回報發送結果，error 為 null 代表成功</summary>
    public void ReportPublished(Guid id, ItriCnc data, DateTimeOffset at, string? error)
    {
        lock (_gate) Find(id)?.RecordPublish(data, at, error);
    }

    /// <summary>定期把開機中（發送開啟）設備的 PartCount 與累計時間寫回檔案</summary>
    public void CheckpointIfDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (now - _lastCheckpoint < CheckpointInterval) return;
            _lastCheckpoint = now;
            foreach (var d in _devices.Where(d => d.PublishEnabled)) Persist(d, now);
        }
    }

    /// <summary>關閉時把目前狀態完整寫回檔案</summary>
    public void SaveAll()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            foreach (var d in _devices) Persist(d, now);
        }
    }

    private DeviceSnapshot? ApplyAndSave(Guid id, Func<Device, DateTimeOffset, bool> change)
    {
        lock (_gate)
        {
            var d = Find(id);
            if (d is null) return null;
            var now = _time.GetUtcNow();
            if (change(d, now))
            {
                Persist(d, now);
                _logger.LogInformation("[Device] {Topic} → {State}{Publishing}{Alarm}", d.Settings.BaseTopic, d.State,
                    d.PublishEnabled ? "" : "（停止發送）",
                    d.ActiveAlarm is { } a ? $"（警報 {a.Code}）" : "");
            }
            return ToSnapshot(d, now);
        }
    }

    /// <summary>設備本身的規則 + 需要比對其他設備的規則</summary>
    private string? FindRuleViolation(DeviceSettings settings, Guid? exceptId)
    {
        if (Device.GetValidationError(settings) is { } error) return error;
        if (!_brokers.IsAvailable(settings.BrokerId)) return "找不到指定的 MQTT 連線";

        // 同一個 MQTT 連線內 Topic 不可重複；不同連線可以使用相同 Topic
        if (IsTopicTaken(settings, exceptId))
            return $"Topic「{settings.Normalized().BaseTopic}」在「{_brokers.NameOf(settings.BrokerId)}」已被其他設備使用";
        return null;
    }

    private bool IsTopicTaken(DeviceSettings settings, Guid? exceptId = null)
    {
        var topic = settings.Normalized().BaseTopic;
        return _devices.Any(d => d.Id != exceptId && d.Settings.BrokerId == settings.BrokerId && d.Settings.BaseTopic == topic);
    }

    /// <summary>登記要發送的 Topic，已被其他模組使用時回傳錯誤訊息</summary>
    private string? ClaimTopics(Guid id, DeviceSettings settings)
    {
        if (_topics.TryClaim(id, Kind, settings.BrokerId, TopicsOf(settings)) is not { } conflict) return null;
        return $"Topic「{conflict.Topic}」在「{_brokers.NameOf(settings.BrokerId)}」已被其他{conflict.Kind}使用";
    }

    /// <summary>還原存檔的設備時登記 Topic，重複時只提醒，不影響既有設備</summary>
    private void RestoreTopics(Guid id, DeviceSettings settings)
    {
        if (_topics.Restore(id, Kind, settings.BrokerId, TopicsOf(settings)) is { } conflict)
            _logger.LogWarning("[Device] Topic {Topic} 與其他{Kind}重複，請修改其中一個", conflict.Topic, conflict.Kind);
    }

    private static IEnumerable<string> TopicsOf(DeviceSettings settings) => TopicMessageBuilder.TopicsOf(settings.Name, settings.TopicPrefix);

    private string NextDefaultName(DeviceSettings settings)
    {
        for (var i = 1; ; i++)
        {
            var name = $"Mock-CNC-{i:D2}";
            var candidate = (settings with { Name = name }).Normalized();
            if (!IsTopicTaken(candidate) && !_topics.IsTaken(candidate.BrokerId, TopicsOf(candidate))) return name;
        }
    }

    private Device? Find(Guid id) => _devices.FirstOrDefault(d => d.Id == id);

    private void Persist(Device device, DateTimeOffset now)
    {
        try
        {
            _store.Save(device.ToDefinition(now));
        }
        catch (Exception ex)
        {
            // 存檔失敗不影響模擬，設備仍保留在記憶體中
            _logger.LogError(ex, "[Device] {Topic} 存檔失敗", device.Settings.BaseTopic);
        }
    }

    private DeviceSnapshot ToSnapshot(Device d, DateTimeOffset now) => new(
        d.Id,
        d.Settings.Name,
        d.Settings.TopicPrefix,
        d.Settings.BaseTopic,
        d.Settings.BrokerId,
        _brokers.NameOf(d.Settings.BrokerId),
        d.Settings.IntervalMs,
        d.State,
        d.PartCountAt(now),
        d.LastData,
        d.LastPublishedAt,
        d.LastError,
        d.PublishEnabled,
        d.ActiveAlarm);
}
