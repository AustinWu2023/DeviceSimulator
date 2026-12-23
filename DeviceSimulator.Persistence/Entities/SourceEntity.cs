namespace DeviceSimulator.Persistence.Entities;

/// <summary>三種設備共用的欄位</summary>
public abstract class SourceEntity : BaseEntity
{
    protected SourceEntity() { }
    protected SourceEntity(Guid id, DateTimeOffset createdAt) : base(id, createdAt) { }

    /// <summary>null 代表系統預設連線（由設定檔管理，不在資料庫中）</summary>
    public Guid? BrokerId { get; private set; }
    public string Name { get; private set; } = "";
    public string TopicPrefix { get; private set; } = "";
    public int IntervalMs { get; private set; }
    public bool PublishEnabled { get; private set; }

    protected void SetSource(Guid? brokerId, string name, string topicPrefix, int intervalMs, bool publishEnabled)
    {
        BrokerId = brokerId == Guid.Empty ? null : brokerId;
        Name = name;
        TopicPrefix = topicPrefix;
        IntervalMs = intervalMs;
        PublishEnabled = publishEnabled;
    }
}
