using EnergyMeterSimulator.Models;
using MqttBrokerManagement;

namespace EnergyMeterSimulator.Simulation;

/// <summary>電流環設定不符合規則</summary>
public sealed class EnergyMeterValidationException(string message) : ArgumentException(message);

/// <summary>電流環的設定</summary>
/// <param name="Name">名稱，同時是 Topic 最後一段，例：meter-01</param>
/// <param name="Voltage">標稱電壓（V）</param>
/// <param name="RunningCurrent">運轉時的最大電流（A），加工循環中粗加工時會達到</param>
/// <param name="StandbyCurrent">待機時的電流（A）</param>
/// <param name="Reversed">電流環反接：功率、功率因數為負值（電流是有效值，仍為正），累計用電量遞減</param>
public sealed record EnergyMeterSettings(
    string Name,
    string TopicPrefix,
    Guid BrokerId,
    int IntervalMs,
    double Voltage,
    double RunningCurrent,
    double StandbyCurrent,
    bool Reversed)
    : ISourceSettings<EnergyMeterSettings>
{
    public string Topic => TopicPath.Join(TopicPrefix, Name);

    public EnergyMeterSettings WithName(string name) => this with { Name = name };

    /// <summary>名稱去除前後空白，前綴去除前後空白與斜線</summary>
    public EnergyMeterSettings Normalized() =>
        this with { Name = (Name ?? "").Trim(), TopicPrefix = TopicPath.Normalize(TopicPrefix) };
}

/// <summary>已成功發送的一筆讀值，用來畫電流曲線</summary>
public readonly record struct CurrentSample(DateTimeOffset At, double Amps, double Watts);

/// <summary>
/// 電流環（充血模型）：自己負責用電狀態、累計用電量與發送排程，讀值由 <see cref="MachineLoad"/> 計算。
/// 累計用電量 = 功率對時間的累加，所以下游用差值算出的用電會與功率一致。
/// 不是執行緒安全的，由 <see cref="EnergyMeterManager"/> 負責加鎖。
/// </summary>
public sealed class EnergyMeter : ISource<EnergyMeterSettings, FinderPayload>
{
    public const int MaxNameLength = 100;
    public const double MinVoltage = 100;
    public const double MaxVoltage = 440;
    public const double MaxCurrent = 100;  // 電流環量程（A）
    public const double MaxEnergy = 1e9;

    /// <summary>保留多久的讀值供畫面顯示曲線</summary>
    public static readonly TimeSpan HistoryWindow = TimeSpan.FromMinutes(5);

    private readonly MachineLoad _load;
    private double _energy;             // 上次結算時的累計用電量（kWh）
    private DateTimeOffset _settledAt;  // 上次結算的時間
    private DateTimeOffset _stateSince; // 何時進入目前的用電狀態，加工循環由此開始
    private DateTimeOffset _nextPublishAt;

    private EnergyMeter(Guid id, EnergyMeterSettings settings, DateTimeOffset createdAt)
    {
        Id = id;
        _load = new MachineLoad(id);
        Settings = settings;
        CreatedAt = createdAt;
    }

    public Guid Id { get; }
    public EnergyMeterSettings Settings { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public LoadState State { get; private set; } = LoadState.Standby;
    public bool PublishEnabled { get; private set; } = true;

    // 最近一次發送的結果
    public FinderPayload? LastData { get; private set; }
    public DateTimeOffset? LastPublishedAt { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>最近 5 分鐘成功發送的讀值，由舊到新。只存在記憶體，重啟後重新累積</summary>
    public IReadOnlyList<CurrentSample> History { get; private set; } = [];

    // ---------- 建立 / 還原 / 存檔 ----------

    /// <summary>新增電流環：初始為待機，立即發送一次</summary>
    /// <param name="initialEnergy">起始的累計用電量（kWh），接續真實電表的讀值時使用</param>
    /// <exception cref="EnergyMeterValidationException">設定不符合規則</exception>
    public static EnergyMeter Create(EnergyMeterSettings settings, double initialEnergy, DateTimeOffset now)
    {
        var s = settings.Normalized();
        EnsureValid(s);
        if (GetEnergyValidationError(initialEnergy) is { } error) throw new EnergyMeterValidationException(error);
        return new EnergyMeter(Guid.NewGuid(), s, now)
        {
            _energy = initialEnergy,
            _settledAt = now,
            _stateSince = now,
            _nextPublishAt = now
        };
    }

    /// <summary>從存檔還原，服務停機期間不計用電，運轉中的加工循環從起始位置重新開始</summary>
    public static EnergyMeter Restore(EnergyMeterDefinition def, DateTimeOffset now)
    {
        var settings = new EnergyMeterSettings(def.Name, def.TopicPrefix, def.BrokerId, def.IntervalMs,
            def.Voltage, def.RunningCurrent, def.StandbyCurrent, def.Reversed);
        return new EnergyMeter(def.Id, settings, def.CreatedAt)
        {
            State = def.State,
            PublishEnabled = def.PublishEnabled,
            _energy = def.TotalEnergy,
            _settledAt = now,
            _stateSince = now,
            _nextPublishAt = now
        };
    }

    public EnergyMeterDefinition ToDefinition(DateTimeOffset now) => new()
    {
        Id = Id,
        Name = Settings.Name,
        TopicPrefix = Settings.TopicPrefix,
        BrokerId = Settings.BrokerId,
        IntervalMs = Settings.IntervalMs,
        Voltage = Settings.Voltage,
        RunningCurrent = Settings.RunningCurrent,
        StandbyCurrent = Settings.StandbyCurrent,
        Reversed = Settings.Reversed,
        State = State,
        PublishEnabled = PublishEnabled,
        TotalEnergy = EnergyAt(now),
        CreatedAt = CreatedAt
    };

    /// <summary>檢查設定，回傳錯誤訊息；合法時回傳 null</summary>
    public static string? GetValidationError(EnergyMeterSettings settings)
    {
        var s = settings.Normalized();
        if (s.Name.Length == 0) return "請輸入電流環名稱";
        if (s.Name.Length > MaxNameLength) return $"電流環名稱不可超過 {MaxNameLength} 個字";
        if (s.Name.IndexOfAny(['/', '+', '#']) >= 0) return "電流環名稱不可包含 / + # 字元";
        if (TopicPath.GetPrefixError(s.TopicPrefix) is { } prefixError) return prefixError;
        if (PublishInterval.GetValidationError(s.IntervalMs) is { } intervalError) return intervalError;
        // 用 is not 的寫法，NaN 也會被擋下
        if (s.Voltage is not (>= MinVoltage and <= MaxVoltage))
            return $"電壓需介於 {MinVoltage} 到 {MaxVoltage} V";
        if (s.RunningCurrent is not (> 0 and <= MaxCurrent)) return $"運轉電流需大於 0，且不超過 {MaxCurrent} A";
        if (s.StandbyCurrent is not >= 0 || s.StandbyCurrent > s.RunningCurrent)
            return "待機電流需大於等於 0，且不超過運轉電流";
        return null;
    }

    public static string? GetEnergyValidationError(double energy) =>
        energy is >= -MaxEnergy and <= MaxEnergy ? null : "起始累計用電量超出範圍";

    // ---------- 設定與控制 ----------
    // 改變前先用舊的設定結算用電，再立即發送一次

    /// <summary>修改設定，用電狀態與累計用電量不受影響</summary>
    /// <exception cref="EnergyMeterValidationException">設定不符合規則</exception>
    public void Reconfigure(EnergyMeterSettings settings, DateTimeOffset now)
    {
        var s = settings.Normalized();
        EnsureValid(s);
        AccumulateEnergy(now);
        Settings = s;
        _nextPublishAt = now;
    }

    /// <summary>切換用電狀態，回傳是否有改變</summary>
    public bool SwitchTo(LoadState state, DateTimeOffset now)
    {
        if (State == state) return false;
        AccumulateEnergy(now);
        State = state;
        _stateSince = now;
        _nextPublishAt = now;
        return true;
    }

    /// <summary>
    /// 電表斷線：停止發送。斷線期間機台仍在用電，累計用電量會繼續增加，
    /// 恢復連線後的第一筆會一次反映出來，與真實電表相同。
    /// </summary>
    public bool Disconnect(DateTimeOffset now)
    {
        if (!PublishEnabled) return false;
        PublishEnabled = false;
        LastError = null;
        _nextPublishAt = now;
        return true;
    }

    /// <summary>電表恢復連線：立即發送一次，之後依間隔發送</summary>
    public bool Reconnect(DateTimeOffset now)
    {
        if (PublishEnabled) return false;
        PublishEnabled = true;
        _nextPublishAt = now;
        return true;
    }

    // ---------- 讀值與發送 ----------

    /// <summary>目前的累計用電量（kWh），反接時遞減</summary>
    public double EnergyAt(DateTimeOffset now)
    {
        var elapsed = (now - _settledAt).TotalSeconds;
        if (elapsed <= 0) return _energy;

        // 每秒取一次功率來累加。平時每秒都會結算，只有程式被暫停很久才會一次算很長，此時放寬步長避免卡住
        var steps = (int)Math.Clamp(Math.Ceiling(elapsed), 1, 10_000);
        var step = elapsed / steps;
        var wattSeconds = 0.0;
        for (var i = 0; i < steps; i++) wattSeconds += ReadAt(_settledAt.AddSeconds((i + 0.5) * step)).Power * step;
        return _energy + Sign * wattSeconds / 3_600_000;
    }

    /// <summary>到了發送時間就回傳這次要發送的資料，並排定下一次；還沒到或已停止發送時回傳 null</summary>
    public FinderPayload? TakeDueMessage(DateTimeOffset now)
    {
        // 停止發送期間也要持續結算，機台仍在用電
        if ((now - _settledAt).TotalSeconds >= 1) AccumulateEnergy(now);
        if (!PublishEnabled || now < _nextPublishAt) return null;
        // 對齊原本的排程避免累積延遲；落後超過一個間隔時從現在重排，不一次補發
        var next = _nextPublishAt.AddMilliseconds(Settings.IntervalMs);
        _nextPublishAt = next > now ? next : now.AddMilliseconds(Settings.IntervalMs);

        var reading = ReadAt(now);
        return new FinderPayload(
            now.ToUniversalTime().ToString("O"),
            Math.Round(reading.Voltage, 1),
            Math.Round(reading.Current * 1000), // 電流是有效值，反接時仍為正
            Signed(Math.Round(reading.Power, 1)),
            Signed(Math.Round(reading.PowerFactor, 3)),
            Math.Round(EnergyAt(now), 6), // 3 秒的用電約 0.001 kWh，小數位太少會看不出增加
            Math.Round(MachineLoad.GridFrequency(now), 2));
    }

    /// <summary>記錄發送結果，error 為 null 代表成功</summary>
    public void RecordPublish(FinderPayload data, DateTimeOffset at, string? error)
    {
        LastData = data;
        LastError = error;
        if (error is not null) return;
        LastPublishedAt = at;
        // 每次換成新的清單，已交給畫面的舊清單不會被改到
        History = [.. History.Where(s => at - s.At <= HistoryWindow), new CurrentSample(at, data.Current / 1000, data.PowerConsumption)];
    }

    private int Sign => Settings.Reversed ? -1 : 1;

    private double Signed(double value) => value == 0 ? 0 : Sign * value; // 避免停機時出現 -0

    private PowerReading ReadAt(DateTimeOffset at) => _load.Read(Settings, State, at, at - _stateSince);

    private void AccumulateEnergy(DateTimeOffset now)
    {
        _energy = EnergyAt(now);
        if (now > _settledAt) _settledAt = now;
    }

    private static void EnsureValid(EnergyMeterSettings settings)
    {
        if (GetValidationError(settings) is { } error) throw new EnergyMeterValidationException(error);
    }
}
