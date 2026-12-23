using EnergyMeterSimulator.Models;
using EnergyMeterSimulator.Persistence;
using MqttBrokerManagement;

namespace EnergyMeterSimulator.Simulation;

/// <summary>提供給 Web UI / API 顯示的電流環快照</summary>
public sealed record EnergyMeterSnapshot(
    Guid Id,
    EnergyMeterSettings Settings,
    string BrokerName,
    LoadState State,
    bool PublishEnabled,
    double TotalEnergy,
    FinderPayload? LastData,
    DateTimeOffset? LastPublishedAt,
    string? LastError,
    IReadOnlyList<CurrentSample> History);

/// <summary>新增 / 編輯的結果：成功時 Meter 有值；失敗時 Error 為錯誤訊息</summary>
public sealed record EnergyMeterResult(EnergyMeterSnapshot? Meter, string? Error = null, bool NotFound = false)
{
    public static EnergyMeterResult Fail(string error) => new(null, error);
    public static EnergyMeterResult Missing() => new(null, "找不到此電流環，可能已被刪除", NotFound: true);
}

/// <summary>Worker 要發送的一筆資料</summary>
public sealed record EnergyMeterPublishJob(Guid SourceId, Guid BrokerId, string Topic, FinderPayload Data)
    : PublishJob(SourceId, BrokerId, Topic)
{
    public override IEnumerable<(string Topic, object Payload)> GetMessages() => [(Topic, Data)];
}

/// <summary>
/// 管理所有電流環（協調者）：負責執行緒安全、存檔，以及同一個 MQTT 連線內 Topic 不可重複的規則。
/// 單一電流環的讀值與用電累計由 <see cref="EnergyMeter"/> 自己負責。
/// </summary>
public sealed class EnergyMeterManager : IBrokerUsage
{
    // 累計用電量只存在記憶體中，定期寫回檔案，避免異常關閉時遺失太多
    private static readonly TimeSpan CheckpointInterval = TimeSpan.FromSeconds(30);

    /// <summary>設備種類，用於 Topic 重複的錯誤訊息</summary>
    private const string Kind = "電流環";

    private readonly object _gate = new();
    private readonly List<EnergyMeter> _meters;
    private readonly IEnergyMeterStore _store;
    private readonly MqttBrokerManager _brokers;
    private readonly TopicRegistry _topics;
    private readonly TimeProvider _time;
    private readonly ILogger<EnergyMeterManager> _logger;
    private DateTimeOffset _lastCheckpoint;

    public EnergyMeterManager(IEnergyMeterStore store, MqttBrokerManager brokers, TopicRegistry topics, TimeProvider time,
        ILogger<EnergyMeterManager> logger)
    {
        _store = store;
        _brokers = brokers;
        _topics = topics;
        _time = time;
        _logger = logger;

        var now = _time.GetUtcNow();
        _lastCheckpoint = now;
        _meters = [.. _store.Load().Select(def => EnergyMeter.Restore(def, now))];
        foreach (var m in _meters) RestoreTopics(m.Id, m.Settings);
    }

    /// <summary>
    /// 由 MQTT 連線的預設前綴推算電流環的前綴：在後面加上 /finder（例：factory/line1 → factory/line1/finder）。
    /// </summary>
    public static string DefaultPrefix(string? brokerPrefix)
    {
        var prefix = TopicPath.Normalize(brokerPrefix);
        return prefix.Length == 0 ? "finder" : $"{prefix}/finder";
    }

    public IReadOnlyList<EnergyMeterSnapshot> GetAll()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            return _meters.Select(m => ToSnapshot(m, now)).ToList();
        }
    }

    public EnergyMeterSnapshot? Get(Guid id)
    {
        lock (_gate) return Find(id) is { } m ? ToSnapshot(m, _time.GetUtcNow()) : null;
    }

    public int CountByBroker(Guid brokerId)
    {
        lock (_gate) return _meters.Count(m => m.Settings.BrokerId == brokerId);
    }

    /// <summary>新增電流環，名稱留空時自動命名為 meter-xx</summary>
    public EnergyMeterResult Add(EnergyMeterSettings settings, double initialEnergy = 0)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(settings.Name)) settings = settings with { Name = NextDefaultName(settings) };
            if ((FindRuleViolation(settings, exceptId: null) ?? EnergyMeter.GetEnergyValidationError(initialEnergy)) is { } error)
                return EnergyMeterResult.Fail(error);

            var now = _time.GetUtcNow();
            var meter = EnergyMeter.Create(settings, initialEnergy, now);
            if (ClaimTopics(meter.Id, meter.Settings) is { } conflict) return EnergyMeterResult.Fail(conflict);
            _meters.Add(meter);
            Persist(now);
            _logger.LogInformation("[EnergyMeter] 新增 {Topic}", meter.Settings.Topic);
            return new EnergyMeterResult(ToSnapshot(meter, now));
        }
    }

    public EnergyMeterResult Update(Guid id, EnergyMeterSettings settings)
    {
        lock (_gate)
        {
            if (Find(id) is not { } meter) return EnergyMeterResult.Missing();
            if (FindRuleViolation(settings, exceptId: id) is { } error) return EnergyMeterResult.Fail(error);

            var now = _time.GetUtcNow();
            if (ClaimTopics(id, settings.Normalized()) is { } conflict) return EnergyMeterResult.Fail(conflict);
            meter.Reconfigure(settings, now);
            Persist(now);
            _logger.LogInformation("[EnergyMeter] 更新 {Topic}", meter.Settings.Topic);
            return new EnergyMeterResult(ToSnapshot(meter, now));
        }
    }

    /// <summary>刪除電流環，找不到時回傳 false</summary>
    public bool Remove(Guid id)
    {
        lock (_gate)
        {
            if (Find(id) is not { } meter) return false;
            _meters.Remove(meter);
            _topics.Release(id);
            Persist(_time.GetUtcNow());
            _logger.LogInformation("[EnergyMeter] 刪除 {Topic}", meter.Settings.Topic);
            return true;
        }
    }

    /// <summary>切換用電狀態，找不到時回傳 null</summary>
    public EnergyMeterSnapshot? SwitchTo(Guid id, LoadState state) => ApplyAndSave(id, (m, now) => m.SwitchTo(state, now));

    /// <summary>電表斷線（停止發送），找不到時回傳 null</summary>
    public EnergyMeterSnapshot? Disconnect(Guid id) => ApplyAndSave(id, (m, now) => m.Disconnect(now));

    /// <summary>電表恢復連線（開啟發送），找不到時回傳 null</summary>
    public EnergyMeterSnapshot? Reconnect(Guid id) => ApplyAndSave(id, (m, now) => m.Reconnect(now));

    /// <summary>取出到了發送時間的電流環，並產生這次要發送的資料</summary>
    public IReadOnlyList<EnergyMeterPublishJob> TakeDueMessages(DateTimeOffset now)
    {
        lock (_gate)
        {
            var jobs = new List<EnergyMeterPublishJob>();
            foreach (var m in _meters)
                if (m.TakeDueMessage(now) is { } data)
                    jobs.Add(new EnergyMeterPublishJob(m.Id, m.Settings.BrokerId, m.Settings.Topic, data));
            return jobs;
        }
    }

    public void ReportPublished(Guid id, FinderPayload data, DateTimeOffset at, string? error)
    {
        lock (_gate) Find(id)?.RecordPublish(data, at, error);
    }

    /// <summary>定期把累計用電量寫回檔案</summary>
    public void CheckpointIfDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_meters.Count == 0 || now - _lastCheckpoint < CheckpointInterval) return;
            _lastCheckpoint = now;
            Persist(now);
        }
    }

    /// <summary>關閉時把目前狀態完整寫回檔案</summary>
    public void SaveAll()
    {
        lock (_gate)
            if (_meters.Count > 0) Persist(_time.GetUtcNow());
    }

    private EnergyMeterSnapshot? ApplyAndSave(Guid id, Func<EnergyMeter, DateTimeOffset, bool> change)
    {
        lock (_gate)
        {
            if (Find(id) is not { } meter) return null;
            var now = _time.GetUtcNow();
            if (change(meter, now))
            {
                Persist(now);
                _logger.LogInformation("[EnergyMeter] {Topic} → {State}{Publishing}", meter.Settings.Topic, meter.State,
                    meter.PublishEnabled ? "" : "（停止發送）");
            }
            return ToSnapshot(meter, now);
        }
    }

    private string? FindRuleViolation(EnergyMeterSettings settings, Guid? exceptId)
    {
        if (EnergyMeter.GetValidationError(settings) is { } error) return error;
        if (!_brokers.IsAvailable(settings.BrokerId)) return "找不到指定的 MQTT 連線";
        var topic = settings.Normalized().Topic;
        if (_meters.Any(m => m.Id != exceptId && m.Settings.BrokerId == settings.BrokerId && m.Settings.Topic == topic))
            return $"Topic「{topic}」在「{_brokers.NameOf(settings.BrokerId)}」已被其他電流環使用";
        return null;
    }

    /// <summary>登記要發送的 Topic，已被其他模組使用時回傳錯誤訊息</summary>
    private string? ClaimTopics(Guid id, EnergyMeterSettings settings)
    {
        if (_topics.TryClaim(id, Kind, settings.BrokerId, TopicsOf(settings)) is not { } conflict) return null;
        return $"Topic「{conflict.Topic}」在「{_brokers.NameOf(settings.BrokerId)}」已被其他{conflict.Kind}使用";
    }

    /// <summary>還原存檔的設備時登記 Topic，重複時只提醒，不影響既有設備</summary>
    private void RestoreTopics(Guid id, EnergyMeterSettings settings)
    {
        if (_topics.Restore(id, Kind, settings.BrokerId, TopicsOf(settings)) is { } conflict)
            _logger.LogWarning("[EnergyMeter] Topic {Topic} 與其他{Kind}重複，請修改其中一個", conflict.Topic, conflict.Kind);
    }

    private static IEnumerable<string> TopicsOf(EnergyMeterSettings settings) => [settings.Topic];

    private string NextDefaultName(EnergyMeterSettings settings)
    {
        for (var i = 1; ; i++)
        {
            var name = $"meter-{i:D2}";
            var topic = (settings with { Name = name }).Normalized().Topic;
            if (_meters.All(m => m.Settings.BrokerId != settings.BrokerId || m.Settings.Topic != topic) &&
                !_topics.IsTaken(settings.BrokerId, [topic])) return name;
        }
    }

    private EnergyMeter? Find(Guid id) => _meters.FirstOrDefault(m => m.Id == id);

    private void Persist(DateTimeOffset now)
    {
        try
        {
            _store.Save(_meters.Select(m => m.ToDefinition(now)));
        }
        catch (Exception ex)
        {
            // 存檔失敗不影響模擬，電流環仍保留在記憶體中
            _logger.LogError(ex, "[EnergyMeter] 存檔失敗");
        }
    }

    private EnergyMeterSnapshot ToSnapshot(EnergyMeter m, DateTimeOffset now) => new(
        m.Id, m.Settings, _brokers.NameOf(m.Settings.BrokerId), m.State, m.PublishEnabled,
        m.EnergyAt(now), m.LastData, m.LastPublishedAt, m.LastError, m.History);
}
