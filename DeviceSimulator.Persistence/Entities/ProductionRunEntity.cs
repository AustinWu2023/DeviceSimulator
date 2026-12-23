using MqttBrokerManagement;

namespace DeviceSimulator.Persistence.Entities;

/// <summary>
/// 一次生產。刪除設備後仍保留，所以設備 Id 不是外來鍵。
/// 不繼承 <see cref="BaseEntity"/>：開始時間就是建立時間。
/// </summary>
public sealed class ProductionRunEntity
{
    private readonly List<ProductionRunEventEntity> _events = [];

    private ProductionRunEntity() { }

    public Guid Id { get; private set; }
    public ProductionSourceType SourceType { get; private set; }
    public Guid SourceId { get; private set; }
    public string SourceName { get; private set; } = "";
    public string? Program { get; private set; }
    public ProductionRunStatus Status { get; private set; }
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }
    public ProductionEndReason? EndReason { get; private set; }
    public int PartCountAtStart { get; private set; }
    public int PartCount { get; private set; }
    public double ActiveSeconds { get; private set; }
    public double PausedSeconds { get; private set; }
    public int AlarmCount { get; private set; }

    /// <summary>已存檔的事件數，也是最後一個事件的順序</summary>
    public int EventCount { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<ProductionRunEventEntity> Events => _events;

    public static ProductionRunEntity Create(ProductionRunDefinition d, DateTimeOffset now)
    {
        var entity = new ProductionRunEntity
        {
            Id = d.Id,
            SourceType = d.SourceType,
            SourceId = d.SourceId,
            SourceName = d.SourceName,
            Program = d.Program,
            StartedAt = d.StartedAt.ToUniversalTime(),
            PartCountAtStart = d.PartCountAtStart
        };
        entity.Update(d, now);
        return entity;
    }

    /// <summary>更新進度，並加入尚未存檔的事件。不需要先載入既有的事件</summary>
    public void Update(ProductionRunDefinition d, DateTimeOffset now)
    {
        Status = d.Status;
        EndedAt = d.EndedAt?.ToUniversalTime();
        EndReason = d.EndReason;
        PartCount = d.PartCount;
        ActiveSeconds = d.ActiveSeconds;
        PausedSeconds = d.PausedSeconds;
        AlarmCount = d.AlarmCount;
        // 上次可能已寫入但沒有收到回應，重試時略過已經有的
        _events.AddRange(d.Events.Where(e => e.Sequence > EventCount).Select(e => new ProductionRunEventEntity(e)));
        EventCount = d.EventCount;
        UpdatedAt = now.ToUniversalTime();
    }

    public ProductionRunDefinition ToDefinition() => new()
    {
        Id = Id,
        SourceType = SourceType,
        SourceId = SourceId,
        SourceName = SourceName,
        Program = Program,
        Status = Status,
        StartedAt = StartedAt,
        EndedAt = EndedAt,
        EndReason = EndReason,
        PartCountAtStart = PartCountAtStart,
        PartCount = PartCount,
        ActiveSeconds = ActiveSeconds,
        PausedSeconds = PausedSeconds,
        AlarmCount = AlarmCount,
        EventCount = EventCount,
        Events = [.. _events.OrderBy(e => e.Sequence).Select(e => e.ToEvent())]
    };
}

/// <summary>生產期間的一個事件，寫入後不再修改</summary>
public sealed class ProductionRunEventEntity
{
    private ProductionRunEventEntity() { }

    internal ProductionRunEventEntity(ProductionEvent e)
    {
        Sequence = e.Sequence;
        Type = e.Type;
        OccurredAt = e.OccurredAt.ToUniversalTime();
        Reason = e.Reason;
        AlarmCode = e.AlarmCode;
        Message = e.Message;
    }

    public Guid RunId { get; private set; }
    public int Sequence { get; private set; }
    public ProductionEventType Type { get; private set; }
    public DateTimeOffset OccurredAt { get; private set; }
    public ProductionPauseReason? Reason { get; private set; }
    public string? AlarmCode { get; private set; }
    public string? Message { get; private set; }

    internal ProductionEvent ToEvent() => new(Sequence, Type, OccurredAt, Reason, AlarmCode, Message);
}
