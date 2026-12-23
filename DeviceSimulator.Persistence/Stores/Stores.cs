using DeviceSimulator.Persistence.Entities;
using EnergyMeterSimulator.Models;
using ItriCncSimulator.Models;
using ItriCncSimulator.Simulation;
using MqttBrokerManagement;
using PlcSimulator.Models;

namespace DeviceSimulator.Persistence.Stores;

internal sealed class BrokerStore(IDbContextFactory<SimulatorDbContext> factory, PasswordProtector protector)
    : EfStore<MqttBrokerEntity, BrokerDefinition>(factory)
{
    protected override Guid IdOf(BrokerDefinition d) => d.Id;
    protected override MqttBrokerEntity Create(BrokerDefinition d) => MqttBrokerEntity.Create(d, protector);
    protected override void Update(MqttBrokerEntity entity, BrokerDefinition d) => entity.Update(d, protector);
    protected override BrokerDefinition ToDefinition(MqttBrokerEntity entity) => entity.ToDefinition(protector);
}

internal sealed class ItriDeviceStore(IDbContextFactory<SimulatorDbContext> factory)
    : EfStore<ItriDeviceEntity, DeviceDefinition>(factory)
{
    // 資料庫保留所有警報，設備只需要最近幾筆
    protected override IQueryable<ItriDeviceEntity> Include(IQueryable<ItriDeviceEntity> query) =>
        query.Include(x => x.AlarmLogs.OrderByDescending(a => a.RaisedAt).ThenByDescending(a => a.Id).Take(Device.MaxAlarmHistory));

    protected override Guid IdOf(DeviceDefinition d) => d.Id;
    protected override ItriDeviceEntity Create(DeviceDefinition d) => ItriDeviceEntity.Create(d);
    protected override void Update(ItriDeviceEntity entity, DeviceDefinition d) => entity.Update(d);
    protected override DeviceDefinition ToDefinition(ItriDeviceEntity entity) => entity.ToDefinition();
}

internal sealed class EnergyMeterStore(IDbContextFactory<SimulatorDbContext> factory)
    : EfStore<EnergyMeterEntity, EnergyMeterDefinition>(factory)
{
    protected override Guid IdOf(EnergyMeterDefinition d) => d.Id;
    protected override EnergyMeterEntity Create(EnergyMeterDefinition d) => EnergyMeterEntity.Create(d);
    protected override void Update(EnergyMeterEntity entity, EnergyMeterDefinition d) => entity.Update(d);
    protected override EnergyMeterDefinition ToDefinition(EnergyMeterEntity entity) => entity.ToDefinition();
}

internal sealed class PlcStore(IDbContextFactory<SimulatorDbContext> factory)
    : EfStore<PlcEntity, PlcDefinition>(factory)
{
    protected override IQueryable<PlcEntity> Include(IQueryable<PlcEntity> query) =>
        query.Include(x => x.Tags).Include(x => x.Cnc);

    protected override Guid IdOf(PlcDefinition d) => d.Id;
    protected override PlcEntity Create(PlcDefinition d) => PlcEntity.Create(d);
    protected override void Update(PlcEntity entity, PlcDefinition d) => entity.Update(d);
    protected override PlcDefinition ToDefinition(PlcEntity entity) => entity.ToDefinition();
}
