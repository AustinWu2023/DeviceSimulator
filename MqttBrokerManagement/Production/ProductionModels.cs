namespace MqttBrokerManagement;

/// <summary>會記錄生產的設備種類。列舉名稱會存進資料庫，不可任意改名</summary>
public enum ProductionSourceType { Itri, Cnc }

public enum ProductionRunStatus { Running, Paused, Finished }

public enum ProductionEndReason { Completed, DeviceDeleted }

public enum ProductionPauseReason { Manual, PowerOff, FeedHold, Alarm, EmergencyStop, PlcStop }

public enum ProductionEventType { Started, Paused, Resumed, AlarmRaised, AlarmCleared, Finished }

public sealed record ProductionAlarm(string Code, string Message);

/// <summary>設備目前的生產狀況，由各模組的設備提供</summary>
/// <param name="InProgress">生產尚未結束（包含暫停中）</param>
/// <param name="Pause">暫停的原因，null 代表正在加工</param>
/// <param name="PartCount">設備目前的件數</param>
public sealed record ProductionStatus(
    bool InProgress, ProductionPauseReason? Pause, int PartCount, string? Program, ProductionAlarm? Alarm);

/// <summary>生產期間的一個事件，發生後不再修改</summary>
/// <param name="Sequence">同一次生產內從 1 開始的順序</param>
public sealed record ProductionEvent(
    int Sequence, ProductionEventType Type, DateTimeOffset OccurredAt,
    ProductionPauseReason? Reason = null, string? AlarmCode = null, string? Message = null);

/// <summary>一次生產的存檔格式，也用於查詢</summary>
public sealed record ProductionRunDefinition
{
    public Guid Id { get; init; }
    public ProductionSourceType SourceType { get; init; }
    public Guid SourceId { get; init; }

    /// <summary>開始當時的設備名稱</summary>
    public string SourceName { get; init; } = "";
    public string? Program { get; init; }
    public ProductionRunStatus Status { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public ProductionEndReason? EndReason { get; init; }
    public int PartCountAtStart { get; init; }
    public int PartCount { get; init; }
    public double ActiveSeconds { get; init; }
    public double PausedSeconds { get; init; }
    public int AlarmCount { get; init; }

    /// <summary>已發生的事件數，也是最後一個事件的順序</summary>
    public int EventCount { get; init; }

    /// <summary>存檔時只有尚未存檔的事件；查詢單筆時為全部；查詢清單與還原時是空的</summary>
    public IReadOnlyList<ProductionEvent> Events { get; init; } = [];
}
