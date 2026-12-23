using PlcSimulator.Models;

namespace DeviceSimulator.Persistence.Entities;

/// <summary>PLC 與 CNC，用 <see cref="Category"/> 區分廠牌。點位與 CNC 狀態只能透過它修改</summary>
public sealed class PlcEntity : SourceEntity
{
    private readonly List<PlcTagEntity> _tags = [];

    private PlcEntity() { }

    private PlcEntity(Guid id, DateTimeOffset createdAt, PlcCategory category) : base(id, createdAt) =>
        Category = category;

    /// <summary>新增後不可變更</summary>
    public PlcCategory Category { get; private set; }

    /// <summary>true 為 RUN，false 為 STOP</summary>
    public bool Running { get; private set; }

    public IReadOnlyList<PlcTagEntity> Tags => _tags;

    /// <summary>只有 CNC 類別才有</summary>
    public CncStateEntity? Cnc { get; private set; }

    public static PlcEntity Create(PlcDefinition d)
    {
        var entity = new PlcEntity(d.Id, d.CreatedAt, d.Category);
        entity.Update(d);
        return entity;
    }

    public void Update(PlcDefinition d)
    {
        SetSource(d.BrokerId, d.Name, d.TopicPrefix, d.IntervalMs, d.PublishEnabled);
        Running = d.Running;
        UpdateTags(d);

        if (d.Cnc is null) Cnc = null;
        else (Cnc ??= new CncStateEntity()).Update(d.Cnc);
    }

    /// <summary>用名稱比對，只異動有改變的點位。定期存檔很頻繁，不可全部刪除再新增</summary>
    private void UpdateTags(PlcDefinition d)
    {
        var existing = _tags.ToDictionary(t => t.Name);
        for (var i = 0; i < d.Tags.Count; i++)
        {
            var tag = d.Tags[i];
            if (!existing.Remove(tag.Name, out var entity)) _tags.Add(entity = new PlcTagEntity(tag.Name));
            entity.Update(tag, i, d.Values?.GetValueOrDefault(tag.Name));
        }
        foreach (var removed in existing.Values) _tags.Remove(removed);
    }

    public PlcDefinition ToDefinition() => new()
    {
        Id = Id,
        Name = Name,
        Category = Category,
        TopicPrefix = TopicPrefix,
        BrokerId = BrokerId ?? Guid.Empty,
        IntervalMs = IntervalMs,
        Tags = [.. _tags.OrderBy(t => t.SortOrder).Select(t => t.ToTag())],
        Running = Running,
        PublishEnabled = PublishEnabled,
        Values = _tags.OrderBy(t => t.SortOrder).Where(t => t.CurrentValue is not null).ToDictionary(t => t.Name, t => t.CurrentValue!),
        Cnc = Cnc?.ToDefinition(),
        CreatedAt = CreatedAt
    };
}

public sealed class PlcTagEntity
{
    private PlcTagEntity() { }
    internal PlcTagEntity(string name) => Name = name;

    public long Id { get; private set; }
    public Guid PlcId { get; private set; }
    public string Name { get; private set; } = "";
    public int SortOrder { get; private set; }
    public string Address { get; private set; } = "";
    public PlcDataType DataType { get; private set; }
    public PlcTagMode Mode { get; private set; }
    public string InitialValue { get; private set; } = "";
    public decimal MinValue { get; private set; }
    public decimal MaxValue { get; private set; }
    public decimal StepValue { get; private set; }
    public CncSignal? Signal { get; private set; }

    /// <summary>上次存檔時的值，格式依 <see cref="DataType"/></summary>
    public string? CurrentValue { get; private set; }

    internal void Update(PlcTag tag, int sortOrder, string? currentValue)
    {
        SortOrder = sortOrder;
        Address = tag.Address;
        DataType = tag.DataType;
        Mode = tag.Mode;
        InitialValue = tag.InitialValue;
        MinValue = tag.Min;
        MaxValue = tag.Max;
        StepValue = tag.Step;
        Signal = tag.Signal;
        CurrentValue = currentValue;
    }

    internal PlcTag ToTag() => new(Name, Address, DataType, Mode, InitialValue, MinValue, MaxValue, StepValue, Signal);
}

public sealed class CncStateEntity
{
    internal CncStateEntity() { }

    public Guid PlcId { get; private set; }
    public CncState State { get; private set; }
    public double CycleSeconds { get; private set; }
    public double OperationSeconds { get; private set; }
    public int PartCount { get; private set; }
    public string? AlarmCode { get; private set; }

    internal void Update(CncDefinition d)
    {
        State = d.State;
        CycleSeconds = d.CycleSeconds;
        OperationSeconds = d.OperationSeconds;
        PartCount = d.PartCount;
        AlarmCode = d.AlarmCode;
    }

    internal CncDefinition ToDefinition() => new()
    {
        State = State,
        CycleSeconds = CycleSeconds,
        OperationSeconds = OperationSeconds,
        PartCount = PartCount,
        AlarmCode = AlarmCode
    };
}
