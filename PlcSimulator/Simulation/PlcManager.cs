using MqttBrokerManagement;
using PlcSimulator.Models;
using PlcSimulator.Persistence;

namespace PlcSimulator.Simulation;

/// <summary>提供給 Web UI / API 顯示的 PLC 快照</summary>
public sealed record PlcSnapshot(
    Guid Id,
    PlcSettings Settings,
    string BrokerName,
    bool Running,
    FanucState? CncState,
    bool PublishEnabled,
    IReadOnlyList<PlcTagValue> Values,
    PlcPayload? LastData,
    DateTimeOffset? LastPublishedAt,
    string? LastError);

/// <summary>新增 / 編輯的結果：成功時 Plc 有值；失敗時 Error 為錯誤訊息</summary>
public sealed record PlcResult(PlcSnapshot? Plc, string? Error = null, bool NotFound = false)
{
    public static PlcResult Fail(string error) => new(null, error);
    public static PlcResult Missing() => new(null, "找不到此 PLC，可能已被刪除", NotFound: true);
}

/// <summary>Worker 要發送的一筆資料</summary>
public sealed record PlcPublishJob(Guid SourceId, Guid BrokerId, string Topic, PlcPayload Data)
    : PublishJob(SourceId, BrokerId, Topic)
{
    public override IEnumerable<(string Topic, object Payload)> GetMessages() => [(Topic, Data)];
}

/// <summary>
/// 管理所有 PLC（協調者）：負責執行緒安全、存檔，以及同一個 MQTT 連線內 Topic 不可重複的規則。
/// 單一 PLC 的點位與排程由 <see cref="Plc"/> 自己負責。
/// </summary>
public sealed class PlcManager : IBrokerUsage
{
    // 點位的值只存在記憶體中，定期寫回檔案，避免異常關閉時遺失太多
    private static readonly TimeSpan CheckpointInterval = TimeSpan.FromSeconds(30);

    /// <summary>新增 PLC 時的範例點位，涵蓋各種變化方式</summary>
    public static IReadOnlyList<PlcTag> DefaultTags { get; } =
    [
        new("Ready", "M0", PlcDataType.Bool, PlcTagMode.Fixed, "true"),
        new("Heartbeat", "M1", PlcDataType.Bool, PlcTagMode.Toggle, "false"),
        new("Count", "D100", PlcDataType.Int32, PlcTagMode.Increment, "0", 0, 999999, 1),
        new("Temperature", "D200", PlcDataType.Real, PlcTagMode.Random, "0", 20, 30)
    ];

    /// <summary>新增 FANUC 時的範例點位。前 8 個會顯示在戰情看板；座標等 PMC 沒有對應位址的資料留空</summary>
    public static IReadOnlyList<PlcTag> FanucTags { get; } =
    [
        Linked("RunStatus", FanucSignal.RunStatus),
        Linked("SpindleSpeed", FanucSignal.SpindleSpeed, "F40"),
        Linked("SpindleLoad", FanucSignal.SpindleLoad),
        Linked("FeedRate", FanucSignal.FeedRate),
        Linked("AbsoluteX", FanucSignal.AbsoluteX),
        Linked("AbsoluteY", FanucSignal.AbsoluteY),
        Linked("AbsoluteZ", FanucSignal.AbsoluteZ),
        Linked("PartCount", FanucSignal.PartCount, "D100"),
        Linked("MachineX", FanucSignal.MachineX),
        Linked("MachineY", FanucSignal.MachineY),
        Linked("MachineZ", FanucSignal.MachineZ),
        Linked("ProgramName", FanucSignal.ProgramName),
        Linked("ToolNumber", FanucSignal.ToolNumber, "F26"),
        Linked("CycleTime", FanucSignal.CycleTime),
        Linked("OperationTime", FanucSignal.OperationTime),
        Linked("AutoOperation", FanucSignal.AutoOperation, "F0.7"),
        Linked("CycleStart", FanucSignal.CycleStart, "F0.5"),
        Linked("FeedHold", FanucSignal.FeedHold, "F0.4"),
        Linked("ServoReady", FanucSignal.ServoReady, "F0.6"),
        Linked("Alarm", FanucSignal.Alarm, "F1.0"),
        Linked("EmergencyStop", FanucSignal.EmergencyStop, "G8.4"),
        Linked("AlarmNumber", FanucSignal.AlarmNumber),
        Linked("AlarmMessage", FanucSignal.AlarmMessage)
    ];

    public static IReadOnlyList<PlcTag> DefaultTagsOf(PlcCategory category) =>
        category == PlcCategory.Fanuc ? FanucTags : DefaultTags;

    private static PlcTag Linked(string name, FanucSignal signal, string address = "") =>
        new(name, address, FanucCnc.TypeOf(signal), PlcTagMode.Linked, Signal: signal);

    private readonly object _gate = new();
    private readonly List<Plc> _plcs = [];
    private readonly IPlcStore _store;
    private readonly MqttBrokerManager _brokers;
    private readonly TimeProvider _time;
    private readonly ILogger<PlcManager> _logger;
    private DateTimeOffset _lastCheckpoint;

    public PlcManager(IPlcStore store, MqttBrokerManager brokers, TimeProvider time, ILogger<PlcManager> logger)
    {
        _store = store;
        _brokers = brokers;
        _time = time;
        _logger = logger;

        var now = _time.GetUtcNow();
        _lastCheckpoint = now;
        foreach (var def in _store.Load())
        {
            try
            {
                _plcs.Add(Plc.Restore(def, now));
            }
            catch (PlcValidationException ex)
            {
                // 略過壞掉的一台，不影響其他 PLC 與服務啟動
                _logger.LogError(ex, "[Plc] 存檔中的 {Name} 設定不正確，已略過", def.Name);
            }
        }
    }

    /// <summary>由 MQTT 連線的預設前綴推算 PLC 的前綴：在後面加上 /plc（例：factory/line1 → factory/line1/plc）</summary>
    public static string DefaultPrefix(string? brokerPrefix) => TopicPath.Join(brokerPrefix, "plc");

    public IReadOnlyList<PlcSnapshot> GetAll()
    {
        lock (_gate) return _plcs.Select(ToSnapshot).ToList();
    }

    public PlcSnapshot? Get(Guid id)
    {
        lock (_gate) return Find(id) is { } p ? ToSnapshot(p) : null;
    }

    public int CountByBroker(Guid brokerId)
    {
        lock (_gate) return _plcs.Count(p => p.Settings.BrokerId == brokerId);
    }

    /// <summary>新增 PLC，名稱留空時自動命名為 plc-xx</summary>
    public PlcResult Add(PlcSettings settings)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(settings.Name)) settings = settings with { Name = NextDefaultName(settings) };
            if (FindRuleViolation(settings, exceptId: null) is { } error) return PlcResult.Fail(error);

            var plc = Plc.Create(settings, _time.GetUtcNow());
            _plcs.Add(plc);
            Persist();
            _logger.LogInformation("[Plc] 新增 {Topic}", plc.Settings.Topic);
            return new PlcResult(ToSnapshot(plc));
        }
    }

    public PlcResult Update(Guid id, PlcSettings settings)
    {
        lock (_gate)
        {
            if (Find(id) is not { } plc) return PlcResult.Missing();
            if (settings.Category != plc.Settings.Category) return PlcResult.Fail(Plc.CategoryChangedError);
            if (FindRuleViolation(settings, exceptId: id) is { } error) return PlcResult.Fail(error);

            plc.Reconfigure(settings, _time.GetUtcNow());
            Persist();
            _logger.LogInformation("[Plc] 更新 {Topic}", plc.Settings.Topic);
            return new PlcResult(ToSnapshot(plc));
        }
    }

    /// <summary>刪除 PLC，找不到時回傳 false</summary>
    public bool Remove(Guid id)
    {
        lock (_gate)
        {
            if (Find(id) is not { } plc) return false;
            _plcs.Remove(plc);
            Persist();
            _logger.LogInformation("[Plc] 刪除 {Topic}", plc.Settings.Topic);
            return true;
        }
    }

    /// <summary>切換 RUN / STOP，找不到時回傳 null</summary>
    public PlcSnapshot? SetRunning(Guid id, bool running) => ApplyAndSave(id, p => p.SetRunning(running));

    /// <summary>開啟或停止發送，找不到時回傳 null</summary>
    public PlcSnapshot? SetPublishing(Guid id, bool enabled) => ApplyAndSave(id, p => p.SetPublishing(enabled));

    /// <summary>切換 FANUC 的加工狀態，其他類別的 PLC 回傳錯誤</summary>
    public PlcResult SetCncState(Guid id, FanucState state)
    {
        if (!Enum.IsDefined(state)) return PlcResult.Fail("加工狀態不正確");
        try
        {
            return ApplyAndSave(id, p => p.SetCncState(state)) is { } plc ? new PlcResult(plc) : PlcResult.Missing();
        }
        catch (PlcValidationException ex)
        {
            return PlcResult.Fail(ex.Message);
        }
    }

    /// <summary>更新到了間隔的點位，並取出這次要發送的資料</summary>
    public IReadOnlyList<PlcPublishJob> TakeDueMessages(DateTimeOffset now)
    {
        lock (_gate)
        {
            var jobs = new List<PlcPublishJob>();
            foreach (var p in _plcs)
                if (p.TakeDueMessage(now) is { } data)
                    jobs.Add(new PlcPublishJob(p.Id, p.Settings.BrokerId, p.Settings.Topic, data));
            return jobs;
        }
    }

    public void ReportPublished(Guid id, PlcPayload data, DateTimeOffset at, string? error)
    {
        lock (_gate) Find(id)?.RecordPublish(data, at, error);
    }

    /// <summary>定期把點位的值寫回檔案</summary>
    public void CheckpointIfDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_plcs.Count == 0 || now - _lastCheckpoint < CheckpointInterval) return;
            _lastCheckpoint = now;
            Persist();
        }
    }

    /// <summary>關閉時把目前狀態完整寫回檔案</summary>
    public void SaveAll()
    {
        lock (_gate)
            if (_plcs.Count > 0) Persist();
    }

    private PlcSnapshot? ApplyAndSave(Guid id, Func<Plc, bool> change)
    {
        lock (_gate)
        {
            if (Find(id) is not { } plc) return null;
            if (change(plc))
            {
                Persist();
                _logger.LogInformation("[Plc] {Topic} → {State}{CncState}{Publishing}", plc.Settings.Topic,
                    plc.Running ? "RUN" : "STOP", plc.CncState is { } cnc ? $" {cnc}" : "", plc.PublishEnabled ? "" : "（停止發送）");
            }
            return ToSnapshot(plc);
        }
    }

    private string? FindRuleViolation(PlcSettings settings, Guid? exceptId)
    {
        if (Plc.GetValidationError(settings) is { } error) return error;
        if (!_brokers.IsAvailable(settings.BrokerId)) return "找不到指定的 MQTT 連線";
        var topic = settings.Normalized().Topic;
        if (_plcs.Any(p => p.Id != exceptId && p.Settings.BrokerId == settings.BrokerId && p.Settings.Topic == topic))
            return $"Topic「{topic}」在「{_brokers.NameOf(settings.BrokerId)}」已被其他 PLC 使用";
        return null;
    }

    private string NextDefaultName(PlcSettings settings)
    {
        for (var i = 1; ; i++)
        {
            var name = $"plc-{i:D2}";
            var topic = (settings with { Name = name }).Normalized().Topic;
            if (_plcs.All(p => p.Settings.BrokerId != settings.BrokerId || p.Settings.Topic != topic)) return name;
        }
    }

    private Plc? Find(Guid id) => _plcs.FirstOrDefault(p => p.Id == id);

    private void Persist()
    {
        try
        {
            _store.Save(_plcs.Select(p => p.ToDefinition()));
        }
        catch (Exception ex)
        {
            // 存檔失敗不影響模擬，PLC 仍保留在記憶體中
            _logger.LogError(ex, "[Plc] 存檔失敗");
        }
    }

    private PlcSnapshot ToSnapshot(Plc p) => new(
        p.Id, p.Settings, _brokers.NameOf(p.Settings.BrokerId), p.Running, p.CncState, p.PublishEnabled,
        p.CurrentValues, p.LastData, p.LastPublishedAt, p.LastError);
}
