using EnergyMeterSimulator.Models;
using EnergyMeterSimulator.Options;
using EnergyMeterSimulator.Simulation;
using FastEndpoints;
using Microsoft.Extensions.Options;
using MqttBrokerManagement;
using SimulatorWeb.Accounts;

namespace SimulatorWeb.Endpoints.CurrentLoops;

/// <summary>所有電流環 API 共用：路由 /api/power-analyzers（舊網址 /api/current-loops 由 Program.cs 改寫過來）、Swagger 標籤、需要「管理設備」權限</summary>
public sealed class CurrentLoopsGroup : Group
{
    public CurrentLoopsGroup()
    {
        Configure("power-analyzers", ep =>
        {
            ep.Policies(Policies.ManageDevices);
            ep.Description(d => d.WithTags("PowerAnalyzers"));
        });
    }
}

public sealed class ListCurrentLoopsEndpoint(EnergyMeterManager meters)
    : EndpointWithoutRequest<IReadOnlyList<CurrentLoopResponse>>
{
    public override void Configure()
    {
        Get("/");
        Group<CurrentLoopsGroup>();
        Summary(s => s.Summary = "列出所有電流環");
    }

    public override Task HandleAsync(CancellationToken ct) =>
        Send.OkAsync(meters.GetAll().Select(CurrentLoopResponse.From).ToList(), ct);
}

public sealed class GetCurrentLoopEndpoint(EnergyMeterManager meters) : Endpoint<CurrentLoopIdRequest, CurrentLoopResponse>
{
    public override void Configure()
    {
        Get("/{id:guid}");
        Group<CurrentLoopsGroup>();
        Summary(s => s.Summary = "取得單一電流環");
    }

    public override async Task HandleAsync(CurrentLoopIdRequest req, CancellationToken ct)
    {
        if (meters.Get(req.Id) is { } m) await Send.OkAsync(CurrentLoopResponse.From(m), ct);
        else await Send.NotFoundAsync(ct);
    }
}

public sealed class CreateCurrentLoopEndpoint(
    EnergyMeterManager meters, MqttBrokerManager brokers, IOptions<EnergyMeterOptions> options)
    : Endpoint<CreateCurrentLoopRequest, CurrentLoopResponse>
{
    public override void Configure()
    {
        Post("/");
        Group<CurrentLoopsGroup>();
        Summary(s =>
        {
            s.Summary = "新增電流環";
            s.Description = "新增後立即開始依間隔發送，初始為待機狀態。";
            s.ExampleRequest = new CreateCurrentLoopRequest
            {
                Name = "meter-01",
                TopicPrefix = "factory/line1/finder",
                IntervalSeconds = 3,
                Voltage = 220,
                RunningCurrent = 10,
                StandbyCurrent = 1.5,
                InitialEnergy = 0
            };
        });
    }

    public override async Task HandleAsync(CreateCurrentLoopRequest req, CancellationToken ct)
    {
        var brokerId = req.BrokerId ?? MqttBrokerManager.DefaultBrokerId;
        var d = new EnergyMeterDefinition(); // 電壓、電流的預設值
        var defaults = new EnergyMeterSettings("", EnergyMeterManager.DefaultPrefix(brokers.Get(brokerId)?.DefaultTopicPrefix),
            brokerId, options.Value.IntervalMs, d.Voltage, d.RunningCurrent, d.StandbyCurrent, d.Reversed);

        var result = meters.Add(req.ApplyTo(defaults), req.InitialEnergy ?? 0);
        if (result.Error is not null) ThrowError(result.Error);

        await Send.CreatedAtAsync<GetCurrentLoopEndpoint>(
            new { id = result.Meter!.Id }, CurrentLoopResponse.From(result.Meter), cancellation: ct);
    }
}

public sealed class UpdateCurrentLoopEndpoint(EnergyMeterManager meters)
    : Endpoint<UpdateCurrentLoopRequest, CurrentLoopResponse>
{
    public override void Configure()
    {
        Put("/{id:guid}");
        Group<CurrentLoopsGroup>();
        Summary(s =>
        {
            s.Summary = "編輯電流環";
            s.Description = "不帶的欄位維持原值。用電狀態與累計用電量不受影響。";
        });
    }

    public override async Task HandleAsync(UpdateCurrentLoopRequest req, CancellationToken ct)
    {
        if (meters.Get(req.Id) is not { } current)
        {
            await Send.NotFoundAsync(ct);
            return;
        }

        var result = meters.Update(req.Id, req.ApplyTo(current.Settings));
        if (result.NotFound) await Send.NotFoundAsync(ct);
        else if (result.Error is not null) ThrowError(result.Error);
        else await Send.OkAsync(CurrentLoopResponse.From(result.Meter!), ct);
    }
}

public sealed class DeleteCurrentLoopEndpoint(EnergyMeterManager meters) : Endpoint<CurrentLoopIdRequest>
{
    public override void Configure()
    {
        Delete("/{id:guid}");
        Group<CurrentLoopsGroup>();
        Summary(s => s.Summary = "刪除電流環");
    }

    public override async Task HandleAsync(CurrentLoopIdRequest req, CancellationToken ct)
    {
        if (meters.Remove(req.Id)) await Send.NoContentAsync(ct);
        else await Send.NotFoundAsync(ct);
    }
}

/// <summary>用電狀態與發送開關共用邏輯</summary>
public abstract class ControlCurrentLoopEndpoint(string action, string summary, string description,
    Func<Guid, EnergyMeterSnapshot?> apply) : Endpoint<CurrentLoopIdRequest, CurrentLoopResponse>
{
    public override void Configure()
    {
        Post($"/{{id:guid}}/{action}");
        Group<CurrentLoopsGroup>();
        Summary(s =>
        {
            s.Summary = summary;
            s.Description = description;
        });
    }

    public override async Task HandleAsync(CurrentLoopIdRequest req, CancellationToken ct)
    {
        if (apply(req.Id) is { } m) await Send.OkAsync(CurrentLoopResponse.From(m), ct);
        else await Send.NotFoundAsync(ct);
    }
}

public sealed class RunCurrentLoopEndpoint(EnergyMeterManager meters) : ControlCurrentLoopEndpoint(
    "run", "切換為運轉", "開始加工循環（長短與起始位置依電流環而不同），電流在待機電流與運轉電流之間變化。", id => meters.SwitchTo(id, LoadState.Running));

public sealed class StandbyCurrentLoopEndpoint(EnergyMeterManager meters) : ControlCurrentLoopEndpoint(
    "standby", "切換為待機", "以待機電流用電。", id => meters.SwitchTo(id, LoadState.Standby));

public sealed class OffCurrentLoopEndpoint(EnergyMeterManager meters) : ControlCurrentLoopEndpoint(
    "off", "切換為停機", "電流與功率為 0，累計用電量不再變動，仍會持續發送。", id => meters.SwitchTo(id, LoadState.Off));

public sealed class EnableCurrentLoopEndpoint(EnergyMeterManager meters) : ControlCurrentLoopEndpoint(
    "enable", "開啟發送", "恢復依間隔發送，第一筆會反映斷線期間的用電。", id => meters.Reconnect(id));

public sealed class DisableCurrentLoopEndpoint(EnergyMeterManager meters) : ControlCurrentLoopEndpoint(
    "disable", "停止發送", "模擬電表斷線：不再發送，但機台仍在用電，累計用電量會繼續變動。", id => meters.Disconnect(id));
