using MqttBrokerManagement;
using ItriCncSimulator.Infrastructure.MqttMessageBuilder;
using ItriCncSimulator.Models;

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

    public override IEnumerable<TelemetryRow> GetTelemetry()
    {
        var c = Data.Controller;
        return
        [
            new(TelemetryTables.Itri, Name, new Dictionary<string, object>
            {
                ["is_connected"] = Data.IsConnected,
                ["operating_mode"] = (long)c.OperatingMode,
                ["operating_status"] = (long)c.OperatingStatus,
                ["alarm_status"] = c.AlarmStatus,
                ["part_count"] = (long)c.PartCount,
                ["runtime_seconds"] = c.Runtime.TotalSeconds,
                ["operation_seconds"] = c.OperationTime.TotalSeconds,
                ["cycle_seconds"] = c.CycleTime.TotalSeconds,
                ["program"] = c.Program
            })
        ];
    }
}

/// <summary>
/// 管理所有模擬設備（協調者），共用流程見 <see cref="SourceManager{TSource,TSettings,TData,TJob,TSnapshot}"/>。
/// 單台設備的狀態機與資料產生由 <see cref="Device"/> 自己負責。
/// </summary>
public sealed class DeviceManager : SourceManager<Device, DeviceSettings, ItriCnc, ItriPublishJob, DeviceSnapshot>
{
    private readonly IDefinitionStore<DeviceDefinition> _store;
    private readonly IMachineSignals _signals;

    public DeviceManager(IDefinitionStore<DeviceDefinition> store, IProductionRunStore runs, MqttBrokerManager brokers, TopicRegistry topics, IMachineSignals signals,
        TimeProvider time, ILogger<DeviceManager> logger) : base(brokers, topics, time, logger)
    {
        _store = store;
        _signals = signals;

        var now = time.GetUtcNow();
        var saved = _store.Load();
        Production = new ProductionRecorder(runs, ProductionSourceType.Itri, saved.Select(d => d.Id), now, logger);
        foreach (var def in saved) Restore(Device.Restore(def, _signals, now));
    }

    protected override string Kind => " ITRI 設備";
    protected override string KindInModule => "設備";
    protected override string LogTag => "Device";
    protected override string DefaultNamePrefix => "Mock-CNC-";

    /// <summary>新增設備，名稱留空時自動命名為 Mock-CNC-xx</summary>
    public DeviceResult Add(DeviceSettings settings) => ToResult(AddSource(settings, (s, now) => Device.Create(s, _signals, now)));

    /// <summary>編輯設備名稱、Topic 前綴、MQTT 連線與發送間隔</summary>
    public DeviceResult Update(Guid id, DeviceSettings settings) => ToResult(UpdateSource(id, settings));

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

    protected override string? GetValidationError(DeviceSettings settings) => Device.GetValidationError(settings);

    /// <summary>一台設備發送 11 個 Topic，不只是根路徑</summary>
    protected override IEnumerable<string> TopicsOf(DeviceSettings settings) =>
        TopicMessageBuilder.TopicsOf(settings.Name, settings.TopicPrefix);

    protected override ItriPublishJob ToJob(Device d, ItriCnc data) =>
        new(d.Id, d.Settings.BrokerId, d.Settings.Name, d.Settings.TopicPrefix, data);

    protected override ProductionStatus? ProductionOf(Device d, DateTimeOffset now) => d.ProductionAt(now);

    protected override string DescribeState(Device d) =>
        $"{d.State}{(d.PublishEnabled ? "" : "（停止發送）")}{(d.ActiveAlarm is { } a ? $"（警報 {a.Code}）" : "")}";

    protected override void Save(IReadOnlyCollection<Device> devices, DateTimeOffset now) =>
        _store.Save([.. devices.Select(d => d.ToDefinition(now))]);

    protected override void Delete(Guid id) => _store.Delete(id);

    /// <summary>停止發送的設備不會累計，不需要定期存檔</summary>
    protected override bool NeedsCheckpoint(Device d) => d.PublishEnabled;

    private static DeviceResult ToResult(SourceResult<DeviceSnapshot> r) =>
        r.NotFound ? DeviceResult.Missing() : new(r.Snapshot, r.Error);

    protected override DeviceSnapshot ToSnapshot(Device d, DateTimeOffset now) => new(
        d.Id,
        d.Settings.Name,
        d.Settings.TopicPrefix,
        d.Settings.BaseTopic,
        d.Settings.BrokerId,
        BrokerNameOf(d),
        d.Settings.IntervalMs,
        d.State,
        d.PartCountAt(now),
        d.LastData,
        d.LastPublishedAt,
        d.LastError,
        d.PublishEnabled,
        d.ActiveAlarm);
}
