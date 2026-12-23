namespace MqttBrokerManagement;

/// <summary>
/// 一次生產的紀錄（充血模型）：從開始加工到結束，中間可以暫停多次、完成多件。
/// 時間、產量與事件由它自己計算，外部只能回報設備目前的狀況。
/// 不是執行緒安全的，由使用它的 Manager 負責加鎖。
/// </summary>
public sealed class ProductionRun
{
    private readonly List<ProductionEvent> _unsavedEvents = [];
    private readonly ProductionSourceType _sourceType;
    private readonly string _sourceName;
    private readonly string? _program;
    private readonly DateTimeOffset _startedAt;
    private readonly int _partCountAtStart;
    private DateTimeOffset _elapsedUntil; // 時間已計算到什麼時候
    private DateTimeOffset? _endedAt;
    private ProductionEndReason? _endReason;
    private ProductionAlarm? _alarm;
    private bool _alarmKnown; // 還原後第一次回報的警報是重啟前就有的，不算新的警報
    private int _partCount;
    private double _activeSeconds;
    private double _pausedSeconds;
    private int _alarmCount;
    private int _eventCount;

    private ProductionRun(ProductionRunDefinition d, DateTimeOffset now)
    {
        Id = d.Id;
        SourceId = d.SourceId;
        Status = d.Status;
        _sourceType = d.SourceType;
        _sourceName = d.SourceName;
        _program = d.Program;
        _startedAt = d.StartedAt;
        _partCountAtStart = d.PartCountAtStart;
        _endedAt = d.EndedAt;
        _endReason = d.EndReason;
        _partCount = d.PartCount;
        _activeSeconds = d.ActiveSeconds;
        _pausedSeconds = d.PausedSeconds;
        _alarmCount = d.AlarmCount;
        _eventCount = d.EventCount;
        _elapsedUntil = now;
    }

    public Guid Id { get; }
    public Guid SourceId { get; }
    public ProductionRunStatus Status { get; private set; }

    /// <summary>是否要從這個狀況開始一次生產。暫停中的設備等到繼續加工才開始記錄</summary>
    public static bool CanStart(ProductionStatus status) => status is { InProgress: true, Pause: null };

    public static ProductionRun Start(ProductionSourceType type, Guid sourceId, string sourceName, ProductionStatus status, DateTimeOffset now)
    {
        if (!CanStart(status)) throw new InvalidOperationException("設備沒有在加工，不能開始生產紀錄");
        var run = new ProductionRun(new ProductionRunDefinition
        {
            Id = Guid.NewGuid(),
            SourceType = type,
            SourceId = sourceId,
            SourceName = sourceName,
            Program = status.Program,
            Status = ProductionRunStatus.Running,
            StartedAt = now,
            PartCountAtStart = status.PartCount
        }, now)
        {
            _alarm = status.Alarm,
            _alarmKnown = true
        };
        run.AddEvent(ProductionEventType.Started, now);
        return run;
    }

    /// <summary>還原尚未結束的紀錄，網站關閉的期間不計入加工或暫停時間</summary>
    public static ProductionRun Restore(ProductionRunDefinition definition, DateTimeOffset now) => new(definition, now);

    /// <summary>回報設備目前的狀況，由此累計時間與產量，並記錄暫停、繼續、警報與結束</summary>
    public void Observe(ProductionStatus status, DateTimeOffset now)
    {
        EnsureOpen();
        Elapse(now);
        ObserveAlarm(status.Alarm, now);
        if (!status.InProgress)
        {
            // 結束時設備的件數可能已歸零，使用前一次回報的產量
            Close(ProductionEndReason.Completed, now);
            return;
        }

        _partCount = Math.Max(0, status.PartCount - _partCountAtStart);
        if (status.Pause is { } reason && Status == ProductionRunStatus.Running)
        {
            Status = ProductionRunStatus.Paused;
            AddEvent(ProductionEventType.Paused, now, reason);
        }
        else if (status.Pause is null && Status == ProductionRunStatus.Paused)
        {
            Status = ProductionRunStatus.Running;
            AddEvent(ProductionEventType.Resumed, now);
        }
    }

    /// <summary>設備被刪除，生產跟著結束</summary>
    public void EndByDeletion(DateTimeOffset now)
    {
        EnsureOpen();
        Elapse(now);
        Close(ProductionEndReason.DeviceDeleted, now);
    }

    public ProductionRunDefinition ToDefinition() => new()
    {
        Id = Id,
        SourceType = _sourceType,
        SourceId = SourceId,
        SourceName = _sourceName,
        Program = _program,
        Status = Status,
        StartedAt = _startedAt,
        EndedAt = _endedAt,
        EndReason = _endReason,
        PartCountAtStart = _partCountAtStart,
        PartCount = _partCount,
        ActiveSeconds = _activeSeconds,
        PausedSeconds = _pausedSeconds,
        AlarmCount = _alarmCount,
        EventCount = _eventCount,
        Events = [.. _unsavedEvents]
    };

    /// <summary>存檔成功，下次不需要再存相同的事件</summary>
    public void MarkSaved() => _unsavedEvents.Clear();

    private void ObserveAlarm(ProductionAlarm? alarm, DateTimeOffset now)
    {
        if (_alarmKnown && alarm != _alarm)
        {
            if (_alarm is not null) AddEvent(ProductionEventType.AlarmCleared, now, alarm: _alarm);
            if (alarm is not null)
            {
                _alarmCount++;
                AddEvent(ProductionEventType.AlarmRaised, now, alarm: alarm);
            }
        }
        _alarm = alarm;
        _alarmKnown = true;
    }

    private void Elapse(DateTimeOffset now)
    {
        if (now <= _elapsedUntil) return; // 系統時間被往回調整
        var seconds = (now - _elapsedUntil).TotalSeconds;
        if (Status == ProductionRunStatus.Running) _activeSeconds += seconds;
        else _pausedSeconds += seconds;
        _elapsedUntil = now;
    }

    private void Close(ProductionEndReason reason, DateTimeOffset now)
    {
        Status = ProductionRunStatus.Finished;
        _endedAt = now;
        _endReason = reason;
        AddEvent(ProductionEventType.Finished, now);
    }

    private void AddEvent(ProductionEventType type, DateTimeOffset now, ProductionPauseReason? reason = null, ProductionAlarm? alarm = null) =>
        _unsavedEvents.Add(new ProductionEvent(++_eventCount, type, now, reason, alarm?.Code, alarm?.Message));

    private void EnsureOpen()
    {
        if (Status == ProductionRunStatus.Finished) throw new InvalidOperationException("生產已結束，不能再修改");
    }
}
