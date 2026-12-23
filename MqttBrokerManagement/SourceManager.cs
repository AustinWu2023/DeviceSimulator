namespace MqttBrokerManagement;

/// <summary>新增 / 編輯的結果，由各模組轉成自己的結果型別</summary>
public sealed record SourceResult<TSnapshot>(TSnapshot? Snapshot, string? Error = null, bool NotFound = false)
    where TSnapshot : class;

/// <summary>
/// 各模組 Manager 的共用流程（Template Method）：執行緒安全、新增 / 編輯 / 刪除、Topic 不可重複、自動命名、
/// 取出到期的資料與定期存檔。各模組只需提供設定驗證、快照、存檔方式與自己的操作。
/// 建構式中請先用 <see cref="Restore"/> 還原存檔的設備。
/// </summary>
public abstract class SourceManager<TSource, TSettings, TData, TJob, TSnapshot>(
    MqttBrokerManager brokers, TopicRegistry topics, TimeProvider time, ILogger logger) : IBrokerUsage
    where TSource : class, ISource<TSettings, TData>
    where TSettings : class, ISourceSettings<TSettings>
    where TData : class
    where TJob : PublishJob
    where TSnapshot : class
{
    // 累計值只存在記憶體中，定期存檔，避免異常關閉時遺失太多
    private static readonly TimeSpan CheckpointInterval = TimeSpan.FromSeconds(30);

    private readonly object _gate = new();
    private readonly List<TSource> _sources = [];
    private readonly PendingWrites<TSource> _writes = new(s => s.Id, logger, typeof(TSource).Name);
    private DateTimeOffset _lastCheckpoint = time.GetUtcNow();

    // ---------- 由各模組提供 ----------

    /// <summary>設備種類，用於 Topic 重複的錯誤訊息（前後的空白會直接顯示）</summary>
    protected abstract string Kind { get; }

    /// <summary>與同模組的設備重複時，錯誤訊息使用的種類</summary>
    protected virtual string KindInModule => Kind;

    /// <summary>日誌開頭的分類</summary>
    protected abstract string LogTag { get; }

    /// <summary>自動命名的前綴，後面接兩位數編號</summary>
    protected abstract string DefaultNamePrefix { get; }

    protected abstract string? GetValidationError(TSettings settings);

    /// <summary>編輯時需要比對目前設定的規則，沒有則不用覆寫</summary>
    protected virtual string? GetUpdateError(TSource current, TSettings settings) => null;

    /// <summary>實際發送的所有 Topic</summary>
    protected virtual IEnumerable<string> TopicsOf(TSettings settings) => [settings.Topic];

    protected abstract TSnapshot ToSnapshot(TSource source, DateTimeOffset now);
    protected abstract TJob ToJob(TSource source, TData data);

    /// <summary>狀態改變時寫入日誌的文字</summary>
    protected abstract string DescribeState(TSource source);

    // 以下在鎖內呼叫，失敗時直接拋出例外，由共用流程記錄並重試

    /// <summary>存檔列出的設備</summary>
    protected abstract void Save(IReadOnlyCollection<TSource> sources, DateTimeOffset now);

    /// <summary>從存檔移除設備</summary>
    protected abstract void Delete(Guid id);

    /// <summary>是否需要定期存檔（累計值會隨時間改變）</summary>
    protected virtual bool NeedsCheckpoint(TSource source) => true;

    /// <summary>生產紀錄，沒有生產概念的模組為 null。在建構式還原設備前設定</summary>
    protected ProductionRecorder? Production { get; init; }

    /// <summary>設備目前的生產狀況，沒有生產概念的設備回傳 null</summary>
    protected virtual ProductionStatus? ProductionOf(TSource source, DateTimeOffset now) => null;

    // ---------- 共用流程 ----------

    protected string BrokerNameOf(TSource source) => brokers.NameOf(source.Settings.BrokerId);

    public IReadOnlyList<TSnapshot> GetAll()
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            return _sources.Select(s => ToSnapshot(s, now)).ToList();
        }
    }

    public TSnapshot? Get(Guid id)
    {
        lock (_gate) return Find(id) is { } source ? ToSnapshot(source, time.GetUtcNow()) : null;
    }

    /// <summary>使用某個 MQTT 連線的設備數</summary>
    public int CountByBroker(Guid brokerId)
    {
        lock (_gate) return _sources.Count(s => s.Settings.BrokerId == brokerId);
    }

    /// <summary>刪除設備，找不到時回傳 false</summary>
    public bool Remove(Guid id)
    {
        lock (_gate)
        {
            if (Find(id) is not { } source) return false;
            var now = time.GetUtcNow();
            ObserveProduction(source, now);
            Production?.SourceDeleted(id, now);
            _sources.Remove(source);
            topics.Release(id);
            _writes.Delete(id, Delete);
            Production?.Save();
            logger.LogInformation("[{Tag}] 刪除 {Topic}", LogTag, source.Settings.Topic);
            return true;
        }
    }

    /// <summary>取出到了發送時間的設備，並產生這次要發送的資料</summary>
    public IReadOnlyList<TJob> TakeDueMessages(DateTimeOffset now)
    {
        lock (_gate)
        {
            var jobs = new List<TJob>();
            foreach (var source in _sources)
                if (source.TakeDueMessage(now) is { } data) jobs.Add(ToJob(source, data));
            return jobs;
        }
    }

    /// <summary>回報發送結果，error 為 null 代表成功。發送途中被刪除的設備會略過</summary>
    public void ReportPublished(Guid id, TData data, DateTimeOffset at, string? error)
    {
        lock (_gate) Find(id)?.RecordPublish(data, at, error);
    }

    /// <summary>距離上次超過 30 秒時，存檔累計值，並補上先前失敗的</summary>
    public void CheckpointIfDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (now - _lastCheckpoint < CheckpointInterval) return;
            _lastCheckpoint = now;
            foreach (var source in _sources) ObserveProduction(source, now);
            Persist(_sources.Where(NeedsCheckpoint), now);
        }
    }

    /// <summary>關閉時完整存檔目前狀態</summary>
    public void SaveAll()
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            foreach (var source in _sources) ObserveProduction(source, now);
            Persist(_sources, now);
        }
    }

    /// <summary>還原存檔的設備。Topic 重複時只提醒，不影響既有設備</summary>
    protected void Restore(TSource source)
    {
        lock (_gate)
        {
            _sources.Add(source);
            if (topics.Restore(source.Id, Kind, source.Settings.BrokerId, TopicsOf(source.Settings)) is { } conflict)
                logger.LogWarning("[{Tag}] Topic {Topic} 與其他{Kind}重複，請修改其中一個", LogTag, conflict.Topic, conflict.Kind);
            ObserveProduction(source, time.GetUtcNow());
        }
    }

    /// <summary>新增設備，名稱留空時自動命名</summary>
    /// <param name="extraError">設定以外的輸入錯誤，設定正確時才回報</param>
    protected SourceResult<TSnapshot> AddSource(TSettings settings, Func<TSettings, DateTimeOffset, TSource> create,
        string? extraError = null)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(settings.Name)) settings = settings.WithName(NextDefaultName(settings));
            if ((FindRuleViolation(settings, exceptId: null) ?? extraError) is { } error) return new(null, error);

            var now = time.GetUtcNow();
            var source = create(settings, now);
            if (ClaimTopics(source.Id, source.Settings) is { } conflict) return new(null, conflict);
            _sources.Add(source);
            ObserveProduction(source, now);
            Persist([source], now);
            logger.LogInformation("[{Tag}] 新增 {Topic}", LogTag, source.Settings.Topic);
            return new(ToSnapshot(source, now));
        }
    }

    protected SourceResult<TSnapshot> UpdateSource(Guid id, TSettings settings)
    {
        lock (_gate)
        {
            if (Find(id) is not { } source) return new(null, NotFound: true);
            if ((GetUpdateError(source, settings) ?? FindRuleViolation(settings, exceptId: id)) is { } error) return new(null, error);
            if (ClaimTopics(id, settings.Normalized()) is { } conflict) return new(null, conflict);

            var now = time.GetUtcNow();
            ObserveProduction(source, now);
            source.Reconfigure(settings, now);
            ObserveProduction(source, now);
            Persist([source], now);
            logger.LogInformation("[{Tag}] 更新 {Topic}", LogTag, source.Settings.Topic);
            return new(ToSnapshot(source, now));
        }
    }

    /// <summary>執行設備的操作，有改變時才存檔。找不到時回傳 null</summary>
    /// <param name="change">回傳是否有改變</param>
    protected TSnapshot? ApplyAndSave(Guid id, Func<TSource, DateTimeOffset, bool> change)
    {
        lock (_gate)
        {
            if (Find(id) is not { } source) return null;
            var now = time.GetUtcNow();
            ObserveProduction(source, now); // 操作可能讓件數歸零，先記下目前的產量
            if (change(source, now))
            {
                ObserveProduction(source, now);
                Persist([source], now);
                logger.LogInformation("[{Tag}] {Topic} → {State}", LogTag, source.Settings.Topic, DescribeState(source));
            }
            return ToSnapshot(source, now);
        }
    }

    private void Persist(IEnumerable<TSource> changed, DateTimeOffset now)
    {
        // 設備會參照 MQTT 連線，連線要先存成功
        brokers.RetryUnsaved();
        _writes.Save(changed, _sources, items => Save(items, now), Delete);
        Production?.Save();
    }

    private void ObserveProduction(TSource source, DateTimeOffset now)
    {
        if (ProductionOf(source, now) is { } status) Production?.Observe(source.Id, source.Settings.Name, status, now);
    }

    private TSource? Find(Guid id) => _sources.FirstOrDefault(s => s.Id == id);

    /// <summary>設備本身的規則 + 需要比對其他設備的規則</summary>
    private string? FindRuleViolation(TSettings settings, Guid? exceptId)
    {
        if (GetValidationError(settings) is { } error) return error;
        if (!brokers.IsAvailable(settings.BrokerId)) return "找不到指定的 MQTT 連線";

        // 同一個 MQTT 連線內 Topic 不可重複；不同連線可以使用相同 Topic
        var normalized = settings.Normalized();
        return IsTopicTaken(normalized, exceptId) ? TopicTakenError(normalized.Topic, normalized.BrokerId, KindInModule) : null;
    }

    private bool IsTopicTaken(TSettings normalized, Guid? exceptId) => _sources.Any(s =>
        s.Id != exceptId && s.Settings.BrokerId == normalized.BrokerId && s.Settings.Topic == normalized.Topic);

    /// <summary>登記要發送的 Topic，已被其他模組使用時回傳錯誤訊息</summary>
    private string? ClaimTopics(Guid id, TSettings normalized) =>
        topics.TryClaim(id, Kind, normalized.BrokerId, TopicsOf(normalized)) is { } conflict
            ? TopicTakenError(conflict.Topic, normalized.BrokerId, conflict.Kind)
            : null;

    private string TopicTakenError(string topic, Guid brokerId, string kind) =>
        $"Topic「{topic}」在「{brokers.NameOf(brokerId)}」已被其他{kind}使用";

    private string NextDefaultName(TSettings settings)
    {
        for (var i = 1; ; i++)
        {
            var name = $"{DefaultNamePrefix}{i:D2}";
            var candidate = settings.WithName(name).Normalized();
            if (!IsTopicTaken(candidate, exceptId: null) && !topics.IsTaken(candidate.BrokerId, TopicsOf(candidate))) return name;
        }
    }
}
