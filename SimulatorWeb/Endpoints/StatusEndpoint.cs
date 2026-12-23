using EnergyMeterSimulator.Simulation;
using FastEndpoints;
using Microsoft.Extensions.Options;
using MqttBrokerManagement;
using ItriCncSimulator.Models;
using ItriCncSimulator.Options;
using ItriCncSimulator.Simulation;
using PlcSimulator.Simulation;

namespace SimulatorWeb.Endpoints;

/// <summary>服務狀態</summary>
/// <param name="BrokersConnected">已連線的 MQTT 連線數</param>
/// <param name="BrokersTotal">MQTT 連線總數</param>
/// <param name="Brokers">各 MQTT 連線狀態</param>
/// <param name="DefaultIntervalSeconds">新增設備時預設的發送間隔（秒）</param>
/// <param name="DeviceCount">ITRI 設備總數</param>
/// <param name="RunningCount">生產中的 ITRI 設備數</param>
/// <param name="CurrentLoopCount">電流環總數</param>
/// <param name="PlcCount">PLC 總數</param>
public sealed record StatusResponse(
    int BrokersConnected,
    int BrokersTotal,
    IReadOnlyList<BrokerStatus> Brokers,
    double DefaultIntervalSeconds,
    int DeviceCount,
    int RunningCount,
    int CurrentLoopCount,
    int PlcCount);

/// <summary>MQTT 連線狀態</summary>
/// <param name="Id">連線 Id</param>
/// <param name="Name">連線名稱</param>
/// <param name="Address">Host:Port</param>
/// <param name="Connected">是否已連線</param>
/// <param name="LastError">最近一次的連線錯誤</param>
public sealed record BrokerStatus(Guid Id, string Name, string Address, bool Connected, string? LastError);

public sealed class StatusEndpoint(
    MqttBrokerManager brokers,
    DeviceManager devices,
    EnergyMeterManager meters,
    PlcManager plcs,
    IOptions<WorkerOptions> worker) : EndpointWithoutRequest<StatusResponse>
{
    public override void Configure()
    {
        Get("/status");
        Policies(SimulatorWeb.Accounts.Policies.ManageDevices);
        Description(d => d.WithTags("Status"));
        Summary(s => s.Summary = "服務狀態（MQTT 連線、設備數量）");
    }

    public override Task HandleAsync(CancellationToken ct)
    {
        var all = devices.GetAll();
        var brokerList = brokers.GetAll()
            .Select(b => new BrokerStatus(b.Id, b.Name, b.Address, b.IsConnected, b.LastError))
            .ToList();

        return Send.OkAsync(new StatusResponse(
            brokerList.Count(b => b.Connected),
            brokerList.Count,
            brokerList,
            worker.Value.IntervalMs / 1000.0,
            all.Count,
            all.Count(d => d.State == ProductionState.Running),
            meters.GetAll().Count,
            plcs.GetAll().Count), ct);
    }
}
