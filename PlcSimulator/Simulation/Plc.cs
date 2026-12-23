using MqttBrokerManagement;
using PlcSimulator.Models;

namespace PlcSimulator.Simulation;

/// <summary>PLC 設定不符合規則</summary>
public sealed class PlcValidationException(string message) : ArgumentException(message);

/// <summary>PLC 的設定</summary>
/// <param name="Name">名稱，同時是 Topic 最後一段，例：plc-01</param>
/// <param name="IntervalMs">發送間隔，點位的值也是每個間隔變化一次</param>
/// <param name="Category">類別，新增後不可變更</param>
public sealed record PlcSettings(string Name, string TopicPrefix, Guid BrokerId, int IntervalMs, IReadOnlyList<PlcTag> Tags,
    PlcCategory Category = PlcCategory.Generic)
    : ISourceSettings<PlcSettings>
{
    public string Topic => TopicPath.Join(TopicPrefix, Name);

    public PlcSettings WithName(string name) => this with { Name = name };

    /// <summary>是否為 CNC 類別，畫面依此分成 CNC 與 PLC 頁籤</summary>
    public bool IsCnc => CncProfile.Of(Category) is not null;

    /// <summary>名稱去除前後空白，前綴去除前後空白與斜線，點位各自正規化</summary>
    public PlcSettings Normalized() => this with
    {
        Name = (Name ?? "").Trim(),
        TopicPrefix = TopicPath.Normalize(TopicPrefix),
        Tags = [.. (Tags ?? []).Select(t => t.Normalized()).Select(t =>
            PlcTagRules.ChecksAddress(Category) ? t with { Address = t.Address.ToUpperInvariant() } : t)]
    };
}

/// <summary>
/// PLC（充血模型）：自己負責 RUN / STOP、點位目前的值與發送排程，單一點位的規則在 <see cref="PlcTagRules"/>，
/// CNC 類別的加工循環在 <see cref="CncMachine"/>。
/// 不是執行緒安全的，由 <see cref="PlcManager"/> 負責加鎖。
/// </summary>
public sealed class Plc : ISource<PlcSettings, PlcPayload>
{
    public const int MaxNameLength = 100;
    public const int MaxTags = 200;
    public const string CategoryChangedError = "PLC 類別新增後不可變更";

    private readonly CncMachine? _cnc; // 通用類別為 null
    private object[] _values = []; // 與 Settings.Tags 的順序相同
    private DateTimeOffset _nextScanAt;
    private bool _publishNow = true; // 剛新增、重啟或設定改變：立即發送一次目前的值，不等下一個間隔

    private Plc(Guid id, PlcSettings settings, DateTimeOffset createdAt, DateTimeOffset now, CncDefinition? cnc = null)
    {
        Id = id;
        Settings = settings;
        CreatedAt = createdAt;
        if (CncProfile.Of(settings.Category) is not null) _cnc = CncMachine.Restore(settings.Category, cnc);
        _values = [.. settings.Tags.Select(InitialOf)];
        _nextScanAt = now.AddMilliseconds(settings.IntervalMs);
    }

    public Guid Id { get; }
    public PlcSettings Settings { get; private set; }
    public DateTimeOffset CreatedAt { get; }

    /// <summary>true 為 RUN；false 為 STOP，數值不再變化但仍持續發送</summary>
    public bool Running { get; private set; } = true;

    public bool PublishEnabled { get; private set; } = true;

    /// <summary>CNC 的加工狀態，通用類別為 null</summary>
    public CncState? CncState => _cnc?.State;

    /// <summary>CNC 發生中的警報，沒有警報或通用類別時為 null</summary>
    public CncAlarm? ActiveAlarm => _cnc?.ActiveAlarm;

    /// <summary>CNC 目前的生產狀況，通用類別為 null</summary>
    public ProductionStatus? Production => _cnc?.ProductionOf(Running);

    // 最近一次發送的結果
    public PlcPayload? LastData { get; private set; }
    public DateTimeOffset? LastPublishedAt { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>所有點位目前的值，每次都是新的清單</summary>
    public IReadOnlyList<PlcTagValue> CurrentValues =>
        [.. Settings.Tags.Select((t, i) => new PlcTagValue(t.Name, t.Address.Length == 0 ? null : t.Address, _values[i]))];

    // ---------- 建立 / 還原 / 存檔 ----------

    /// <summary>新增 PLC：初始為 RUN，立即以起始值發送一次</summary>
    /// <exception cref="PlcValidationException">設定不符合規則</exception>
    public static Plc Create(PlcSettings settings, DateTimeOffset now)
    {
        var s = settings.Normalized();
        EnsureValid(s);
        return new Plc(Guid.NewGuid(), s, now, now);
    }

    /// <summary>從存檔還原，點位從存檔的值繼續；存檔的值不符合設定時改用起始值</summary>
    /// <exception cref="PlcValidationException">存檔內容不符合規則（例如被手動改壞）</exception>
    public static Plc Restore(PlcDefinition def, DateTimeOffset now)
    {
        var s = new PlcSettings(def.Name, def.TopicPrefix, def.BrokerId, def.IntervalMs, def.Tags, def.Category).Normalized();
        EnsureValid(s);
        var plc = new Plc(def.Id, s, def.CreatedAt, now, def.Cnc)
        {
            Running = def.Running,
            PublishEnabled = def.PublishEnabled
        };
        plc._values = [.. s.Tags.Select(t => plc.RestoreOrInitial(t, def.Values?.GetValueOrDefault(t.Name)))];
        return plc;
    }

    public PlcDefinition ToDefinition() => new()
    {
        Id = Id,
        Name = Settings.Name,
        Category = Settings.Category,
        TopicPrefix = Settings.TopicPrefix,
        BrokerId = Settings.BrokerId,
        IntervalMs = Settings.IntervalMs,
        Tags = [.. Settings.Tags],
        Running = Running,
        PublishEnabled = PublishEnabled,
        Values = Settings.Tags.Select((t, i) => (t.Name, Value: _values[i])).ToDictionary(x => x.Name, x => PlcTagRules.Format(x.Value)),
        Cnc = _cnc?.ToDefinition(),
        CreatedAt = CreatedAt
    };

    /// <summary>檢查設定，回傳錯誤訊息；合法時回傳 null</summary>
    public static string? GetValidationError(PlcSettings settings)
    {
        var s = settings.Normalized();
        if (!Enum.IsDefined(s.Category)) return "PLC 類別不正確";
        if (s.Name.Length == 0) return "請輸入 PLC 名稱";
        if (s.Name.Length > MaxNameLength) return $"PLC 名稱不可超過 {MaxNameLength} 個字";
        if (s.Name.IndexOfAny(['/', '+', '#']) >= 0) return "PLC 名稱不可包含 / + # 字元";
        if (TopicPath.GetPrefixError(s.TopicPrefix) is { } prefixError) return prefixError;
        if (PublishInterval.GetValidationError(s.IntervalMs) is { } intervalError) return intervalError;
        if (s.Tags.Count == 0) return "請至少新增一個點位";
        if (s.Tags.Count > MaxTags) return $"點位不可超過 {MaxTags} 個";
        if (s.Tags.Select(t => PlcTagRules.GetValidationError(t, s.Category)).FirstOrDefault(e => e is not null) is { } tagError) return tagError;
        if (FindDuplicate(s.Tags.Select(t => t.Name), StringComparer.Ordinal) is { } name) return $"點位名稱「{name}」重複";
        if (FindDuplicate(s.Tags.Select(t => t.Address).Where(a => a.Length > 0), StringComparer.OrdinalIgnoreCase) is { } address)
            return $"點位位址「{address}」重複";
        return null;
    }

    // ---------- 設定與控制（改變後立即發送一次） ----------

    /// <summary>修改設定。型別、變化方式與起始值都沒變的點位保留目前的值，其他的從起始值重新開始</summary>
    /// <exception cref="PlcValidationException">設定不符合規則</exception>
    public void Reconfigure(PlcSettings settings, DateTimeOffset now)
    {
        var s = settings.Normalized();
        EnsureValid(s);
        if (s.Category != Settings.Category) throw new PlcValidationException(CategoryChangedError);
        var old = Settings.Tags.Select((tag, i) => (tag, Value: _values[i])).ToDictionary(x => x.tag.Name);
        _values = [.. s.Tags.Select(t =>
            old.TryGetValue(t.Name, out var o)
            && (o.tag.DataType, o.tag.Mode, o.tag.InitialValue) == (t.DataType, t.Mode, t.InitialValue)
                ? RestoreOrInitial(t, PlcTagRules.Format(o.Value))
                : InitialOf(t))];
        Settings = s;
        _nextScanAt = now.AddMilliseconds(s.IntervalMs);
        _publishNow = true;
    }

    /// <summary>切換 RUN / STOP，回傳是否有改變</summary>
    public bool SetRunning(bool running)
    {
        if (Running == running) return false;
        Running = running;
        _publishNow = true;
        return true;
    }

    /// <summary>切換 CNC 的加工狀態，回傳是否有改變。STOP 時也會立即反映到連動的點位</summary>
    /// <param name="alarmCode">要觸發的警報代號，只用於警報狀態；不指定時使用第一種</param>
    /// <exception cref="PlcValidationException">通用類別沒有加工狀態，或警報代號不正確</exception>
    public bool SetCncState(CncState state, string? alarmCode = null)
    {
        if (_cnc is null) throw new PlcValidationException($"只有 {CncProfile.SupportedNames} 可以切換加工狀態");
        CncAlarm? alarm = null;
        if (alarmCode is not null)
        {
            if (state != Models.CncState.Alarm) throw new PlcValidationException("只有切換為警報時可以指定警報代號");
            var profile = CncProfile.Of(Settings.Category)!;
            alarm = profile.FindAlarm(alarmCode) ?? throw new PlcValidationException(
                $"警報代號不正確，可用的代號：{string.Join("、", profile.Alarms.Select(a => a.Code))}");
        }
        if (!_cnc.SetState(state, alarm)) return false;
        _values = [.. Settings.Tags.Select((t, i) => t.Mode == PlcTagMode.Linked ? InitialOf(t) : _values[i])];
        _publishNow = true;
        return true;
    }

    /// <summary>開啟或停止發送，回傳是否有改變。停止發送是模擬通訊中斷，RUN 中的點位仍會繼續變化</summary>
    public bool SetPublishing(bool enabled)
    {
        if (PublishEnabled == enabled) return false;
        PublishEnabled = enabled;
        if (enabled) _publishNow = true;
        else LastError = null;
        return true;
    }

    // ---------- 發送 ----------

    /// <summary>到了間隔就更新點位；需要發送時回傳這次的資料，否則回傳 null</summary>
    public PlcPayload? TakeDueMessage(DateTimeOffset now)
    {
        var scan = now >= _nextScanAt;
        if (scan)
        {
            // 對齊原本的排程避免累積延遲；落後超過一個間隔時從現在重排，不一次補發
            var next = _nextScanAt.AddMilliseconds(Settings.IntervalMs);
            _nextScanAt = next > now ? next : now.AddMilliseconds(Settings.IntervalMs);
            if (Running)
            {
                _cnc?.Advance(Settings.IntervalMs / 1000d);
                _values = [.. Settings.Tags.Select((t, i) =>
                    t.Mode == PlcTagMode.Linked ? InitialOf(t) : PlcTagRules.Next(t, _values[i]))];
            }
        }
        if (!PublishEnabled || !(scan || _publishNow)) return null;
        _publishNow = false;
        return new PlcPayload(now.ToUniversalTime().ToString("O"), Running, CurrentValues);
    }

    /// <summary>記錄發送結果，error 為 null 代表成功</summary>
    public void RecordPublish(PlcPayload data, DateTimeOffset at, string? error)
    {
        LastData = data;
        LastError = error;
        if (error is null) LastPublishedAt = at;
    }

    /// <summary>連動點位為 CNC 目前的值，其他點位為起始值</summary>
    private object InitialOf(PlcTag tag) =>
        tag.Mode == PlcTagMode.Linked ? _cnc!.ValueOf(tag.Signal!.Value) : PlcTagRules.Initial(tag);

    private object RestoreOrInitial(PlcTag tag, string? text) =>
        (tag.Mode == PlcTagMode.Linked ? null : PlcTagRules.RestoreValue(tag, text)) ?? InitialOf(tag);

    private static string? FindDuplicate(IEnumerable<string> items, StringComparer comparer) =>
        items.GroupBy(x => x, comparer).FirstOrDefault(g => g.Count() > 1)?.Key;

    private static void EnsureValid(PlcSettings settings)
    {
        if (GetValidationError(settings) is { } error) throw new PlcValidationException(error);
    }
}
