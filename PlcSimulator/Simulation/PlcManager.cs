using MqttBrokerManagement;
using PlcSimulator.Models;

namespace PlcSimulator.Simulation;

/// <summary>提供給 Web UI / API 顯示的 PLC 快照</summary>
public sealed record PlcSnapshot(
    Guid Id,
    PlcSettings Settings,
    string BrokerName,
    bool Running,
    CncState? CncState,
    CncAlarm? ActiveAlarm,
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
public sealed record PlcPublishJob(Guid SourceId, Guid BrokerId, string Topic, string Name, PlcPayload Data)
    : PublishJob(SourceId, BrokerId, Topic)
{
    public override IEnumerable<(string Topic, object Payload)> GetMessages() => [(Topic, Data)];

    /// <summary>點位由使用者自訂，所以每個點位各記錄一筆。布林存成 0 或 1，才能和數字一樣畫成趨勢圖</summary>
    public override IEnumerable<TelemetryRow> GetTelemetry() => Data.Tags.Select(t => new TelemetryRow(TelemetryTables.Plc, Name,
        new Dictionary<string, object>
        {
            [t.Value is string ? "text" : "value"] = t.Value switch
            {
                string text => text,
                bool on => on ? 1.0 : 0.0,
                var number => Convert.ToDouble(number, System.Globalization.CultureInfo.InvariantCulture)
            }
        }, t.Name));
}

/// <summary>
/// 管理所有 PLC（協調者），共用流程見 <see cref="SourceManager{TSource,TSettings,TData,TJob,TSnapshot}"/>。
/// 單一 PLC 的點位與排程由 <see cref="Plc"/> 自己負責。
/// </summary>
public sealed class PlcManager : SourceManager<Plc, PlcSettings, PlcPayload, PlcPublishJob, PlcSnapshot>
{
    /// <summary>新增 PLC 時的範例點位，涵蓋各種變化方式</summary>
    public static IReadOnlyList<PlcTag> DefaultTags { get; } =
    [
        new("Ready", "M0", PlcDataType.Bool, PlcTagMode.Fixed, "true"),
        new("Heartbeat", "M1", PlcDataType.Bool, PlcTagMode.Toggle, "false"),
        new("Count", "D100", PlcDataType.Int32, PlcTagMode.Increment, "0", 0, 999999, 1),
        new("Temperature", "D200", PlcDataType.Real, PlcTagMode.Random, "0", 20, 30)
    ];

    /// <summary>新增 SIMATIC S7 時的範例點位，位址不重疊</summary>
    private static readonly IReadOnlyList<PlcTag> S7Tags =
    [
        new("Ready", "M0.0", PlcDataType.Bool, PlcTagMode.Fixed, "true"),
        new("Heartbeat", "M0.1", PlcDataType.Bool, PlcTagMode.Toggle, "false"),
        new("StartButton", "I0.0", PlcDataType.Bool, PlcTagMode.Fixed, "false"),
        new("MotorOn", "Q0.0", PlcDataType.Bool, PlcTagMode.Fixed, "true"),
        new("Count", "DB1.DBD0", PlcDataType.Int32, PlcTagMode.Increment, "0", 0, 999999, 1),
        new("Temperature", "DB1.DBD4", PlcDataType.Real, PlcTagMode.Random, "0", 20, 30),
        new("MotorSpeed", "DB1.DBW8", PlcDataType.Int16, PlcTagMode.Random, "0", 1480, 1500),
        new("ProductCode", "DB1.DBB10", PlcDataType.String, PlcTagMode.Fixed, "A-01")
    ];

    /// <summary>新增三菱 MELSEC 時的範例點位；X、Y 的編號在八進位（FX）與十六進位（Q、iQ-R）的機種都有效</summary>
    private static readonly IReadOnlyList<PlcTag> MelsecTags =
    [
        new("Ready", "M0", PlcDataType.Bool, PlcTagMode.Fixed, "true"),
        new("Heartbeat", "M1", PlcDataType.Bool, PlcTagMode.Toggle, "false"),
        new("StartButton", "X0", PlcDataType.Bool, PlcTagMode.Fixed, "false"),
        new("MotorOn", "Y10", PlcDataType.Bool, PlcTagMode.Fixed, "true"),
        new("Count", "D100", PlcDataType.Int32, PlcTagMode.Increment, "0", 0, 999999, 1),
        new("Temperature", "D102", PlcDataType.Real, PlcTagMode.Random, "0", 20, 30),
        new("MotorSpeed", "D104", PlcDataType.Int16, PlcTagMode.Random, "0", 1480, 1500),
        new("ProductCode", "D110", PlcDataType.String, PlcTagMode.Fixed, "A-01")
    ];

    /// <summary>新增歐姆龍 SYSMAC 時的範例點位</summary>
    private static readonly IReadOnlyList<PlcTag> SysmacTags =
    [
        new("Ready", "W0.00", PlcDataType.Bool, PlcTagMode.Fixed, "true"),
        new("Heartbeat", "W0.01", PlcDataType.Bool, PlcTagMode.Toggle, "false"),
        new("StartButton", "0.00", PlcDataType.Bool, PlcTagMode.Fixed, "false"),
        new("MotorOn", "1.00", PlcDataType.Bool, PlcTagMode.Fixed, "true"),
        new("Count", "D100", PlcDataType.Int32, PlcTagMode.Increment, "0", 0, 999999, 1),
        new("Temperature", "D102", PlcDataType.Real, PlcTagMode.Random, "0", 20, 30),
        new("MotorSpeed", "D104", PlcDataType.Int16, PlcTagMode.Random, "0", 1480, 1500),
        new("ProductCode", "D110", PlcDataType.String, PlcTagMode.Fixed, "A-01")
    ];

    /// <summary>此類別的範例點位</summary>
    public static IReadOnlyList<PlcTag> DefaultTagsOf(PlcCategory category) => category switch
    {
        PlcCategory.S7 => S7Tags,
        PlcCategory.Melsec => MelsecTags,
        PlcCategory.Sysmac => SysmacTags,
        _ => CncProfile.Of(category)?.Tags ?? DefaultTags
    };

    private readonly IDefinitionStore<PlcDefinition> _store;

    public PlcManager(IDefinitionStore<PlcDefinition> store, IProductionRunStore runs, MqttBrokerManager brokers, TopicRegistry topics, TimeProvider time,
        ILogger<PlcManager> logger) : base(brokers, topics, time, logger)
    {
        _store = store;

        var now = time.GetUtcNow();
        var saved = _store.Load();
        Production = new ProductionRecorder(runs, ProductionSourceType.Cnc, saved.Select(d => d.Id), now, logger);
        foreach (var def in saved)
        {
            try
            {
                Restore(Plc.Restore(def, now));
            }
            catch (PlcValidationException ex)
            {
                // 略過壞掉的一台，不影響其他 PLC 與服務啟動；存檔不會被刪除
                logger.LogError(ex, "[Plc] 存檔中的 {Name} 設定不正確，已略過", def.Name);
            }
        }
    }

    protected override string Kind => " PLC ";
    protected override string LogTag => "Plc";
    protected override string DefaultNamePrefix => "plc-";

    /// <summary>由 MQTT 連線的預設前綴推算 PLC 的前綴：在後面加上 /plc（例：factory/line1 → factory/line1/plc）</summary>
    public static string DefaultPrefix(string? brokerPrefix) => TopicPath.Join(brokerPrefix, "plc");

    /// <summary>新增 PLC，名稱留空時自動命名為 plc-xx</summary>
    public PlcResult Add(PlcSettings settings) => ToResult(AddSource(settings, Plc.Create));

    public PlcResult Update(Guid id, PlcSettings settings) => ToResult(UpdateSource(id, settings));

    /// <summary>切換 RUN / STOP，找不到時回傳 null</summary>
    public PlcSnapshot? SetRunning(Guid id, bool running) => ApplyAndSave(id, (p, _) => p.SetRunning(running));

    /// <summary>開啟或停止發送，找不到時回傳 null</summary>
    public PlcSnapshot? SetPublishing(Guid id, bool enabled) => ApplyAndSave(id, (p, _) => p.SetPublishing(enabled));

    /// <summary>切換 CNC 的加工狀態，通用類別的 PLC 回傳錯誤</summary>
    public PlcResult SetCncState(Guid id, CncState state, string? alarmCode = null)
    {
        if (!Enum.IsDefined(state)) return PlcResult.Fail("加工狀態不正確");
        try
        {
            return ApplyAndSave(id, (p, _) => p.SetCncState(state, alarmCode)) is { } plc ? new PlcResult(plc) : PlcResult.Missing();
        }
        catch (PlcValidationException ex)
        {
            return PlcResult.Fail(ex.Message);
        }
    }

    protected override string? GetValidationError(PlcSettings settings) => Plc.GetValidationError(settings);

    protected override string? GetUpdateError(Plc current, PlcSettings settings) =>
        settings.Category == current.Settings.Category ? null : Plc.CategoryChangedError;

    protected override PlcPublishJob ToJob(Plc p, PlcPayload data) => new(p.Id, p.Settings.BrokerId, p.Settings.Topic, p.Settings.Name, data);

    protected override ProductionStatus? ProductionOf(Plc p, DateTimeOffset now) => p.Production;

    protected override string DescribeState(Plc p) =>
        $"{(p.Running ? "RUN" : "STOP")}{(p.CncState is { } cnc ? $" {cnc}" : "")}{(p.PublishEnabled ? "" : "（停止發送）")}";

    protected override void Save(IReadOnlyCollection<Plc> plcs, DateTimeOffset now) =>
        _store.Save([.. plcs.Select(p => p.ToDefinition())]);

    protected override void Delete(Guid id) => _store.Delete(id);

    private static PlcResult ToResult(SourceResult<PlcSnapshot> r) => r.NotFound ? PlcResult.Missing() : new(r.Snapshot, r.Error);

    protected override PlcSnapshot ToSnapshot(Plc p, DateTimeOffset now) => new(
        p.Id, p.Settings, BrokerNameOf(p), p.Running, p.CncState, p.ActiveAlarm, p.PublishEnabled,
        p.CurrentValues, p.LastData, p.LastPublishedAt, p.LastError);
}
