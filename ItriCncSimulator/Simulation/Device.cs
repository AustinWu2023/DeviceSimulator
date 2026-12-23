using ItriCncSimulator.Models;
using ItriCncSimulator.Models.ITRI;
using MqttBrokerManagement;

namespace ItriCncSimulator.Simulation;

/// <summary>設備設定不符合規則（名稱、Topic 前綴、發送間隔）</summary>
public sealed class DeviceValidationException(string message) : ArgumentException(message);

/// <summary>
/// 模擬設備（充血模型）：自己負責生產狀態機、PartCount 累加、發送排程與要發送的資料，
/// 外部只能透過方法改變狀態，保證設備永遠處於合法狀態。
/// 不是執行緒安全的，由 <see cref="DeviceManager"/> 負責加鎖；
/// 需要比對其他設備的規則（同一個 MQTT 連線內 Topic 不可重複）也由 DeviceManager 檢查。
/// </summary>
public sealed class Device : ISource<DeviceSettings, ItriCnc>
{
    public const int MaxNameLength = 100;

    // 生產中每秒執行一行，執行完從頭循環。行數刻意用質數，避免與發送間隔成倍數時永遠停在同一行
    private static readonly string[] NcBlocks =
    [
        "G90 G54 G17",
        "T01 M06",
        "S3000 M03",
        "G00 X0. Y0.",
        "G43 H01 Z50.",
        "M08",
        "G01 Z-5. F200",
        "G01 X100. F500",
        "G01 Y80.",
        "G02 X80. Y100. R20.",
        "G01 X0.",
        "G00 Z50. M09",
        "G91 G28 Z0. M05"
    ];

    /// <summary>系統預設 MQTT 連線（設定檔中的 MQTT）的 Id</summary>
    public static readonly Guid DefaultBrokerId = Guid.Empty;

    private readonly IMachineSignals _signals;
    private int _partCount;               // 暫停 / 待機時的 PartCount；生產中為開始累加前的基準值
    private DateTimeOffset? _runningSince; // 生產中：從何時開始累加
    private TimeSpan _operationTime;       // 開始這次生產前已累積的加工時間
    private TimeSpan _runtime;             // 這次開機前已累計的開機時間
    private DateTimeOffset? _poweredSince; // 開機中（發送開啟）：從何時開始累計
    private DateTimeOffset _nextPublishAt;
    private bool _offlinePending;          // 剛停止發送，還要送一次 IsConnected = false
    private int? _heldMode;                // 待機 / 暫停時固定的加工模式
    private TimeSpan? _heldCycleTime;      // 待機 / 暫停時固定的 Cycle Time
    private string _program;               // 加工程式名稱，每次從待機開始生產時更換
    private string _alarmHistory = "";     // 警報紀錄，最舊的在最前面，最多 MaxAlarmHistory 筆；解除後仍保留

    private Device(Guid id, DeviceSettings settings, DateTimeOffset createdAt, IMachineSignals signals, string? program = null)
    {
        Id = id;
        Settings = settings;
        CreatedAt = createdAt;
        _signals = signals;
        _program = string.IsNullOrWhiteSpace(program) ? signals.NextProgramName() : program;
    }

    public Guid Id { get; }
    public DeviceSettings Settings { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public ProductionState State { get; private set; } = ProductionState.Idle;
    public bool PublishEnabled { get; private set; } = true;

    /// <summary>發生中的警報，null 代表沒有警報</summary>
    public AlarmType? ActiveAlarm { get; private set; }

    // 最近一次發送的結果
    public ItriCnc? LastData { get; private set; }
    public DateTimeOffset? LastPublishedAt { get; private set; }
    public string? LastError { get; private set; }

    // ---------- 建立 / 還原 / 存檔 ----------

    /// <summary>新增設備：初始為待機、PartCount = 0，立即發送一次</summary>
    /// <exception cref="DeviceValidationException">名稱、前綴或間隔不符合規則</exception>
    public static Device Create(DeviceSettings settings, IMachineSignals signals, DateTimeOffset now)
    {
        var s = settings.Normalized();
        EnsureValid(s);
        return new Device(Guid.NewGuid(), s, now, signals) { _nextPublishAt = now, _poweredSince = now };
    }

    /// <summary>從存檔還原。重啟前是生產中的設備，從重啟當下繼續累加（停機期間不計）</summary>
    public static Device Restore(DeviceDefinition def, IMachineSignals signals, DateTimeOffset now) =>
        new(def.Id, new DeviceSettings(def.Name, def.TopicPrefix, def.BrokerId ?? DefaultBrokerId, def.IntervalMs),
            def.CreatedAt, signals, def.Program)
        {
            State = def.State,
            PublishEnabled = def.PublishEnabled,
            _partCount = Math.Max(0, def.PartCount),
            _runningSince = def.State == ProductionState.Running ? now : null,
            _operationTime = def.OperationTime,
            _runtime = def.Runtime,
            _poweredSince = def.PublishEnabled ? now : null,
            _alarmHistory = RestoreAlarmHistory(def.AlarmHistory),
            ActiveAlarm = AlarmType.Find(def.ActiveAlarmCode),
            _nextPublishAt = now
        };

    /// <summary>轉成存檔格式，PartCount 為當下的值</summary>
    public DeviceDefinition ToDefinition(DateTimeOffset now) => new()
    {
        Id = Id,
        Name = Settings.Name,
        TopicPrefix = Settings.TopicPrefix,
        // 預設連線存成 null，與舊版設備資料相容
        BrokerId = Settings.BrokerId == DefaultBrokerId ? null : Settings.BrokerId,
        IntervalMs = Settings.IntervalMs,
        State = State,
        PublishEnabled = PublishEnabled,
        PartCount = PartCountAt(now),
        Runtime = RuntimeAt(now),
        OperationTime = OperationTimeAt(now),
        Program = _program,
        AlarmHistory = _alarmHistory,
        ActiveAlarmCode = ActiveAlarm?.Code,
        CreatedAt = CreatedAt
    };

    /// <summary>檢查設定，回傳錯誤訊息；合法時回傳 null</summary>
    public static string? GetValidationError(DeviceSettings settings)
    {
        var s = settings.Normalized();
        if (s.Name.Length == 0) return "請輸入設備名稱";
        if (s.Name.Length > MaxNameLength) return $"設備名稱不可超過 {MaxNameLength} 個字";
        if (s.Name.Contains('/') || TopicPath.ContainsWildcard(s.Name)) return "設備名稱不可包含 / + # 字元";
        if (TopicPath.ContainsWildcard(s.TopicPrefix)) return "Topic 前綴不可包含 + # 字元";
        return PublishInterval.GetValidationError(s.IntervalMs);
    }

    // ---------- 設定 ----------

    /// <summary>修改名稱、前綴、MQTT 連線與間隔。生產狀態與 PartCount 不受影響，用新的 Topic 立即發送一次</summary>
    /// <exception cref="DeviceValidationException">名稱、前綴或間隔不符合規則</exception>
    public void Reconfigure(DeviceSettings settings, DateTimeOffset now)
    {
        var s = settings.Normalized();
        EnsureValid(s);
        if (s.IntervalMs != Settings.IntervalMs && State == ProductionState.Running)
        {
            // 間隔同時是生產速度：先結算舊速度的件數與時間，再從現在起用新速度累加
            _partCount = PartCountAt(now);
            _operationTime = OperationTimeAt(now);
            _runningSince = now;
        }
        Settings = s;
        _nextPublishAt = now;
    }

    // ---------- 生產控制 ----------
    // 回傳是否有改變；狀態不允許的操作（例如待機時暫停）不做任何事。
    // 狀態改變時立即發送一次，讓下游馬上看到。

    /// <summary>開始 / 繼續生產：每個發送間隔 PartCount +1。已停止發送時不可開始</summary>
    public bool StartProduction(DateTimeOffset now)
    {
        if (State == ProductionState.Running || !PublishEnabled) return false;
        if (State == ProductionState.Idle) _program = _signals.NextProgramName();
        State = ProductionState.Running;
        _runningSince = now;
        _nextPublishAt = now;
        return true;
    }

    /// <summary>暫停生產：PartCount 停止累加，保留目前數值</summary>
    public bool PauseProduction(DateTimeOffset now)
    {
        if (State != ProductionState.Running) return false;
        _partCount = PartCountAt(now);
        _operationTime = OperationTimeAt(now);
        _runningSince = null;
        State = ProductionState.Paused;
        _nextPublishAt = now;
        return true;
    }

    /// <summary>生產結束：PartCount 歸零，回到待機；累積加工時間保留</summary>
    public bool FinishProduction(DateTimeOffset now)
    {
        _operationTime = OperationTimeAt(now);
        State = ProductionState.Idle;
        _partCount = 0;
        _runningSince = null;
        _nextPublishAt = now;
        return true;
    }

    // ---------- 警報 ----------
    // 警報與生產互相獨立：觸發或解除都不影響生產狀態與 PartCount

    /// <summary>alarmhistory 最多保留的筆數（實際 ITRI 設備為 50 筆，模擬器只需 10 筆）；滿了之後排除最早的</summary>
    public const int MaxAlarmHistory = 10;

    /// <summary>alarmhistory 多筆之間的分隔符，與下游系統解析的格式一致</summary>
    private const char AlarmHistorySeparator = ';';

    /// <summary>
    /// 觸發警報，持續到解除為止；已有其他警報時換成新的。已停止發送（關機）時不可觸發。
    /// 新警報接在 alarmhistory 最後面，超過 MaxAlarmHistory 筆時排除最前面最早的
    /// </summary>
    public bool RaiseAlarm(AlarmType alarm, DateTimeOffset now)
    {
        if (!PublishEnabled || ActiveAlarm == alarm) return false;
        ActiveAlarm = alarm;
        _alarmHistory = JoinAlarmHistory(SplitAlarmHistory(_alarmHistory).Append(alarm.ToAlarmLogEntry(now)));
        _nextPublishAt = now;
        return true;
    }

    /// <summary>解除警報，alarmhistory 仍保留</summary>
    public bool ClearAlarm(DateTimeOffset now)
    {
        if (ActiveAlarm is null) return false;
        ActiveAlarm = null;
        _nextPublishAt = now;
        return true;
    }

    // 不可 Trim：欄位前後的空白是實際設備的格式
    private static IEnumerable<string> SplitAlarmHistory(string? history) =>
        (history ?? "").Split(AlarmHistorySeparator, StringSplitOptions.RemoveEmptyEntries);

    private static string JoinAlarmHistory(IEnumerable<string> entries) =>
        string.Join(AlarmHistorySeparator, entries.TakeLast(MaxAlarmHistory));

    // 實際設備的格式：「yyyy-MM-dd HH:mm:ss.000| 警報碼| 等級 | 訊息」
    private static readonly System.Text.RegularExpressions.Regex DeviceAlarmEntry =
        new(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}\| \S+\| [A-Z]+ \| ");

    /// <summary>還原存檔的 alarmhistory。舊版模擬器的格式跟實際設備不同，略過不還原</summary>
    private static string RestoreAlarmHistory(string? history) =>
        JoinAlarmHistory(SplitAlarmHistory(history).Where(e => DeviceAlarmEntry.IsMatch(e)));

    // ---------- 發送開關 ----------

    /// <summary>機台開機：恢復依間隔發送，生產狀態不變</summary>
    public bool PowerOn(DateTimeOffset now)
    {
        if (PublishEnabled) return false;
        PublishEnabled = true;
        _poweredSince = now;
        _offlinePending = false;
        _nextPublishAt = now;
        return true;
    }

    /// <summary>
    /// 機台關機：停止發送：生產中會先暫停並保留 PartCount，
    /// 送出最後一次 IsConnected = false 後不再發送。
    /// </summary>
    public bool PowerOff(DateTimeOffset now)
    {
        if (!PublishEnabled) return false;
        PauseProduction(now);
        _runtime = RuntimeAt(now);
        _poweredSince = null;
        PublishEnabled = false;
        _offlinePending = true;
        LastError = null;
        _nextPublishAt = now;
        return true;
    }

    // ---------- 發送 ----------

    /// <summary>目前的 PartCount（生產中 = 基準值 + 開始後經過的完整發送間隔數）</summary>
    public int PartCountAt(DateTimeOffset now)
    {
        if (State != ProductionState.Running || _runningSince is null) return _partCount;
        return (int)Math.Min(int.MaxValue, _partCount + CompletedIntervals(now));
    }

    private long CompletedIntervals(DateTimeOffset now) =>
        Elapsed(_runningSince, now).Ticks / TimeSpan.FromMilliseconds(Settings.IntervalMs).Ticks;

    /// <summary>累計開機時間：發送開啟期間持續增加，停止發送（關機）時不計</summary>
    public TimeSpan RuntimeAt(DateTimeOffset now) => _runtime + Elapsed(_poweredSince, now);

    /// <summary>累積加工時間：只有生產中才增加，生產結束不歸零</summary>
    public TimeSpan OperationTimeAt(DateTimeOffset now) => _operationTime + Elapsed(_runningSince, now);

    private static TimeSpan Elapsed(DateTimeOffset? since, DateTimeOffset now) =>
        since is { } s && now > s ? now - s : TimeSpan.Zero;

    private static TimeSpan WholeSeconds(TimeSpan t) => TimeSpan.FromSeconds(Math.Floor(t.TotalSeconds));

    /// <summary>
    /// 到了發送時間就回傳這次要發送的資料，並排定下一次；還沒到或不需發送時回傳 null。
    /// 生產中排在下一次 PartCount +1 的時間，讓每次發送剛好多一件；其他狀態排在「現在 + 間隔」。
    /// 兩者都從現在往後排，避免 MQTT 卡住後一次補發大量訊息。
    /// </summary>
    public ItriCnc? TakeDueMessage(DateTimeOffset now)
    {
        if (now < _nextPublishAt) return null;
        _nextPublishAt = State == ProductionState.Running && _runningSince is { } since
            ? since.AddMilliseconds((CompletedIntervals(now) + 1) * (double)Settings.IntervalMs)
            : now.AddMilliseconds(Settings.IntervalMs);

        if (PublishEnabled) return BuildPayload(now);
        if (!_offlinePending) return null;

        // 停止發送：只在剛關閉時送一次離線訊息
        _offlinePending = false;
        var offline = BuildPayload(now);
        offline.IsConnected = false;
        return offline;
    }

    /// <summary>記錄發送結果，error 為 null 代表成功</summary>
    public void RecordPublish(ItriCnc data, DateTimeOffset at, string? error)
    {
        LastData = data;
        LastError = error;
        if (error is null) LastPublishedAt = at;
    }

    private ItriCnc BuildPayload(DateTimeOffset now)
    {
        // 加工模式、Cycle Time、連線狀態由 IMachineSignals 產生；運行狀態、PartCount、累計時間與 NC code 由生產控制決定。
        // 待機 / 暫停時機台沒在加工，加工模式與 Cycle Time 固定為最後一次的值，不再變動。
        if (State == ProductionState.Running || _heldMode is null || _heldCycleTime is null)
        {
            _heldMode = _signals.NextOperatingMode();
            _heldCycleTime = _signals.NextCycleTime();
        }

        var operationTime = OperationTimeAt(now);
        return new ItriCnc
        {
            IsConnected = _signals.NextIsConnected(),
            Controller = new Controller
            {
                OperatingMode = _heldMode.Value,
                OperatingStatus = State switch
                {
                    ProductionState.Running => 2, // 運行中
                    ProductionState.Paused => 1,  // 暫停中
                    _ => 0                        // 準備就緒
                },
                AlarmStatus = ActiveAlarm is not null,
                AlarmHistory = _alarmHistory,
                Program = _program,
                // 加工時間每過 1 秒執行下一行；待機時沒有執行程式
                CurrentBlock = State == ProductionState.Idle ? "" : NcBlocks[(long)operationTime.TotalSeconds % NcBlocks.Length],
                PartCount = PartCountAt(now),
                OperationTime = WholeSeconds(operationTime),
                CycleTime = _heldCycleTime.Value,
                Runtime = WholeSeconds(RuntimeAt(now))
            }
        };
    }

    private static void EnsureValid(DeviceSettings settings)
    {
        if (GetValidationError(settings) is { } error) throw new DeviceValidationException(error);
    }
}
