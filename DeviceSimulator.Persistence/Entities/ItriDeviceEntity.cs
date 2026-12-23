using ItriCncSimulator.Models;

namespace DeviceSimulator.Persistence.Entities;

public sealed class ItriDeviceEntity : SourceEntity
{
    private readonly List<ItriAlarmLogEntity> _alarmLogs = [];

    private ItriDeviceEntity() { }
    private ItriDeviceEntity(Guid id, DateTimeOffset createdAt) : base(id, createdAt) { }

    public ProductionState State { get; private set; }
    public int PartCount { get; private set; }
    public TimeSpan Runtime { get; private set; }
    public TimeSpan OperationTime { get; private set; }
    public string? Program { get; private set; }
    public string? ActiveAlarmCode { get; private set; }

    /// <summary>載入時只會取最近的幾筆，不一定是全部</summary>
    public IReadOnlyList<ItriAlarmLogEntity> AlarmLogs => _alarmLogs;

    public static ItriDeviceEntity Create(DeviceDefinition d)
    {
        var entity = new ItriDeviceEntity(d.Id, d.CreatedAt);
        entity.Update(d);
        return entity;
    }

    public void Update(DeviceDefinition d)
    {
        SetSource(d.BrokerId, d.Name, d.TopicPrefix, d.IntervalMs, d.PublishEnabled);
        State = d.State;
        PartCount = d.PartCount;
        Runtime = d.Runtime;
        OperationTime = d.OperationTime;
        Program = d.Program;
        ActiveAlarmCode = d.ActiveAlarmCode;

        // 設備只記得最近幾筆，資料庫保留全部，所以只新增、不刪除
        foreach (var alarm in d.Alarms)
            if (!_alarmLogs.Any(log => log.IsSameAs(alarm))) _alarmLogs.Add(new ItriAlarmLogEntity(alarm));
    }

    public DeviceDefinition ToDefinition() => new()
    {
        Id = Id,
        Name = Name,
        TopicPrefix = TopicPrefix,
        BrokerId = BrokerId,
        IntervalMs = IntervalMs,
        State = State,
        PublishEnabled = PublishEnabled,
        PartCount = PartCount,
        Runtime = Runtime,
        OperationTime = OperationTime,
        Program = Program,
        Alarms = [.. _alarmLogs.OrderBy(log => log.RaisedAt).ThenBy(log => log.Id).Select(log => log.ToRecord())],
        ActiveAlarmCode = ActiveAlarmCode,
        CreatedAt = CreatedAt
    };
}

/// <summary>一筆警報紀錄，寫入後不再修改</summary>
public sealed class ItriAlarmLogEntity
{
    private ItriAlarmLogEntity() { }

    internal ItriAlarmLogEntity(AlarmRecord alarm)
    {
        AlarmCode = alarm.Code;
        Level = alarm.Level;
        Message = alarm.Message;
        RaisedAt = ToStoredTime(alarm.RaisedAt);
    }

    public long Id { get; private set; }
    public Guid DeviceId { get; private set; }
    public string AlarmCode { get; private set; } = "";
    public AlarmLevel Level { get; private set; }
    public string Message { get; private set; } = "";
    public DateTimeOffset RaisedAt { get; private set; }

    internal bool IsSameAs(AlarmRecord alarm) => AlarmCode == alarm.Code && RaisedAt == ToStoredTime(alarm.RaisedAt);

    internal AlarmRecord ToRecord() => new(RaisedAt, AlarmCode, Level, Message);

    /// <summary>PostgreSQL 只精確到微秒，先去掉多餘的位數，存檔前後才能正確比對</summary>
    private static DateTimeOffset ToStoredTime(DateTimeOffset time)
    {
        var utc = time.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
