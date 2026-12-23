using EnergyMeterSimulator.Models;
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
public sealed record EnergyMeterPublishJob(Guid SourceId, Guid BrokerId, string Topic, string Name, FinderPayload Data)
    : PublishJob(SourceId, BrokerId, Topic)
{
    public override IEnumerable<(string Topic, object Payload)> GetMessages() => [(Topic, Data)];

    public override IEnumerable<TelemetryRow> GetTelemetry() =>
    [
        new(TelemetryTables.EnergyMeter, Name, new Dictionary<string, object>
        {
            ["voltage"] = Data.Voltage,
            ["current_ma"] = Data.Current,
            ["power_w"] = Data.PowerConsumption,
            ["power_factor"] = Data.PowerFactor,
            ["total_energy_kwh"] = Data.TotalEnergy,
            ["frequency"] = Data.Frequence
        })
    ];
}

/// <summary>
/// 管理所有電流環（協調者），共用流程見 <see cref="SourceManager{TSource,TSettings,TData,TJob,TSnapshot}"/>。
/// 單一電流環的讀值與用電累計由 <see cref="EnergyMeter"/> 自己負責。
/// </summary>
public sealed class EnergyMeterManager
    : SourceManager<EnergyMeter, EnergyMeterSettings, FinderPayload, EnergyMeterPublishJob, EnergyMeterSnapshot>
{
    private readonly IDefinitionStore<EnergyMeterDefinition> _store;

    public EnergyMeterManager(IDefinitionStore<EnergyMeterDefinition> store, MqttBrokerManager brokers, TopicRegistry topics, TimeProvider time,
        ILogger<EnergyMeterManager> logger) : base(brokers, topics, time, logger)
    {
        _store = store;

        var now = time.GetUtcNow();
        foreach (var def in _store.Load()) Restore(EnergyMeter.Restore(def, now));
    }

    protected override string Kind => "電流環";
    protected override string LogTag => "EnergyMeter";
    protected override string DefaultNamePrefix => "meter-";

    /// <summary>
    /// 由 MQTT 連線的預設前綴推算電流環的前綴：在後面加上 /finder（例：factory/line1 → factory/line1/finder）。
    /// </summary>
    public static string DefaultPrefix(string? brokerPrefix)
    {
        var prefix = TopicPath.Normalize(brokerPrefix);
        return prefix.Length == 0 ? "finder" : $"{prefix}/finder";
    }

    /// <summary>新增電流環，名稱留空時自動命名為 meter-xx</summary>
    public EnergyMeterResult Add(EnergyMeterSettings settings, double initialEnergy = 0) =>
        ToResult(AddSource(settings, (s, now) => EnergyMeter.Create(s, initialEnergy, now),
            EnergyMeter.GetEnergyValidationError(initialEnergy)));

    public EnergyMeterResult Update(Guid id, EnergyMeterSettings settings) => ToResult(UpdateSource(id, settings));

    /// <summary>切換用電狀態，找不到時回傳 null</summary>
    public EnergyMeterSnapshot? SwitchTo(Guid id, LoadState state) => ApplyAndSave(id, (m, now) => m.SwitchTo(state, now));

    /// <summary>電表斷線（停止發送），找不到時回傳 null</summary>
    public EnergyMeterSnapshot? Disconnect(Guid id) => ApplyAndSave(id, (m, now) => m.Disconnect(now));

    /// <summary>電表恢復連線（開啟發送），找不到時回傳 null</summary>
    public EnergyMeterSnapshot? Reconnect(Guid id) => ApplyAndSave(id, (m, now) => m.Reconnect(now));

    protected override string? GetValidationError(EnergyMeterSettings settings) => EnergyMeter.GetValidationError(settings);

    protected override EnergyMeterPublishJob ToJob(EnergyMeter m, FinderPayload data) =>
        new(m.Id, m.Settings.BrokerId, m.Settings.Topic, m.Settings.Name, data);

    protected override string DescribeState(EnergyMeter m) => $"{m.State}{(m.PublishEnabled ? "" : "（停止發送）")}";

    protected override void Save(IReadOnlyCollection<EnergyMeter> meters, DateTimeOffset now) =>
        _store.Save([.. meters.Select(m => m.ToDefinition(now))]);

    protected override void Delete(Guid id) => _store.Delete(id);

    private static EnergyMeterResult ToResult(SourceResult<EnergyMeterSnapshot> r) =>
        r.NotFound ? EnergyMeterResult.Missing() : new(r.Snapshot, r.Error);

    protected override EnergyMeterSnapshot ToSnapshot(EnergyMeter m, DateTimeOffset now) => new(
        m.Id, m.Settings, BrokerNameOf(m), m.State, m.PublishEnabled,
        m.EnergyAt(now), m.LastData, m.LastPublishedAt, m.LastError, m.History);
}
