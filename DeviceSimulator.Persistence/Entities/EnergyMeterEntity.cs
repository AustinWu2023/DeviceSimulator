using EnergyMeterSimulator.Models;

namespace DeviceSimulator.Persistence.Entities;

public sealed class EnergyMeterEntity : SourceEntity
{
    private EnergyMeterEntity() { }
    private EnergyMeterEntity(Guid id, DateTimeOffset createdAt) : base(id, createdAt) { }

    public double Voltage { get; private set; }
    public double RunningCurrent { get; private set; }
    public double StandbyCurrent { get; private set; }
    public bool Reversed { get; private set; }
    public LoadState State { get; private set; }
    public double TotalEnergy { get; private set; }

    public static EnergyMeterEntity Create(EnergyMeterDefinition d)
    {
        var entity = new EnergyMeterEntity(d.Id, d.CreatedAt);
        entity.Update(d);
        return entity;
    }

    public void Update(EnergyMeterDefinition d)
    {
        SetSource(d.BrokerId, d.Name, d.TopicPrefix, d.IntervalMs, d.PublishEnabled);
        Voltage = d.Voltage;
        RunningCurrent = d.RunningCurrent;
        StandbyCurrent = d.StandbyCurrent;
        Reversed = d.Reversed;
        State = d.State;
        TotalEnergy = d.TotalEnergy;
    }

    public EnergyMeterDefinition ToDefinition() => new()
    {
        Id = Id,
        Name = Name,
        TopicPrefix = TopicPrefix,
        BrokerId = BrokerId ?? Guid.Empty,
        IntervalMs = IntervalMs,
        Voltage = Voltage,
        RunningCurrent = RunningCurrent,
        StandbyCurrent = StandbyCurrent,
        Reversed = Reversed,
        State = State,
        PublishEnabled = PublishEnabled,
        TotalEnergy = TotalEnergy,
        CreatedAt = CreatedAt
    };
}
