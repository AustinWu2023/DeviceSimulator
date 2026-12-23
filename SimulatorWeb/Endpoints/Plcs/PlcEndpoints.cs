using FastEndpoints;
using Microsoft.Extensions.Options;
using MqttBrokerManagement;
using PlcSimulator.Models;
using PlcSimulator.Options;
using PlcSimulator.Simulation;
using SimulatorWeb.Accounts;

namespace SimulatorWeb.Endpoints.Plcs;

/// <summary>所有 PLC API 共用：路由 /api/plcs、Swagger 標籤、需要「管理設備」權限</summary>
public sealed class PlcsGroup : Group
{
    public PlcsGroup()
    {
        Configure("plcs", ep =>
        {
            ep.Policies(Policies.ManageDevices);
            ep.Description(d => d.WithTags("Plcs"));
        });
    }
}

public sealed class ListPlcsEndpoint(PlcManager plcs) : EndpointWithoutRequest<IReadOnlyList<PlcResponse>>
{
    public override void Configure()
    {
        Get("/");
        Group<PlcsGroup>();
        Summary(s => s.Summary = "列出所有 PLC");
    }

    public override Task HandleAsync(CancellationToken ct) =>
        Send.OkAsync(plcs.GetAll().Select(PlcResponse.From).ToList(), ct);
}

public sealed class GetPlcEndpoint(PlcManager plcs) : Endpoint<PlcIdRequest, PlcResponse>
{
    public override void Configure()
    {
        Get("/{id:guid}");
        Group<PlcsGroup>();
        Summary(s => s.Summary = "取得單一 PLC");
    }

    public override async Task HandleAsync(PlcIdRequest req, CancellationToken ct)
    {
        if (plcs.Get(req.Id) is { } p) await Send.OkAsync(PlcResponse.From(p), ct);
        else await Send.NotFoundAsync(ct);
    }
}

public sealed class CreatePlcEndpoint(PlcManager plcs, MqttBrokerManager brokers, IOptions<PlcOptions> options)
    : Endpoint<CreatePlcRequest, PlcResponse>
{
    public override void Configure()
    {
        Post("/");
        Group<PlcsGroup>();
        Summary(s =>
        {
            s.Summary = "新增 PLC";
            s.Description = "新增後立即以 RUN 狀態開始依間隔發送。不帶 tags 時使用該類別的範例點位；category 為 Fanuc、Mazak、Sinumerik 或 MitsubishiCnc 時範例點位包含主軸、進給、座標等 CNC 資料。";
            s.ExampleRequest = new CreatePlcRequest
            {
                Name = "plc-01",
                TopicPrefix = "factory/line1/plc",
                IntervalSeconds = 1,
                Tags =
                [
                    new() { Name = "Ready", Address = "M0", DataType = PlcDataType.Bool, InitialValue = "true" },
                    new() { Name = "Count", Address = "D100", DataType = PlcDataType.Int32, Mode = PlcTagMode.Increment, InitialValue = "0", Max = 999999 },
                    new() { Name = "Temperature", Address = "D200", DataType = PlcDataType.Real, Mode = PlcTagMode.Random, Min = 20, Max = 30 }
                ]
            };
        });
    }

    public override async Task HandleAsync(CreatePlcRequest req, CancellationToken ct)
    {
        var brokerId = req.BrokerId ?? MqttBrokerManager.DefaultBrokerId;
        var defaults = new PlcSettings("", PlcManager.DefaultPrefix(brokers.Get(brokerId)?.DefaultTopicPrefix),
            brokerId, options.Value.IntervalMs,
            PlcManager.DefaultTagsOf(req.Category ?? PlcCategory.Generic));

        var result = plcs.Add(req.ApplyTo(defaults));
        if (result.Error is not null) ThrowError(result.Error);

        await Send.CreatedAtAsync<GetPlcEndpoint>(
            new { id = result.Plc!.Id }, PlcResponse.From(result.Plc), cancellation: ct);
    }
}

public sealed class UpdatePlcEndpoint(PlcManager plcs) : Endpoint<UpdatePlcRequest, PlcResponse>
{
    public override void Configure()
    {
        Put("/{id:guid}");
        Group<PlcsGroup>();
        Summary(s =>
        {
            s.Summary = "編輯 PLC";
            s.Description = "不帶的欄位維持原值；tags 會整組取代。型別、變化方式與 initialValue 都沒變的點位保留目前的值。";
        });
    }

    public override async Task HandleAsync(UpdatePlcRequest req, CancellationToken ct)
    {
        if (plcs.Get(req.Id) is not { } current)
        {
            await Send.NotFoundAsync(ct);
            return;
        }

        var result = plcs.Update(req.Id, req.ApplyTo(current.Settings));
        if (result.NotFound) await Send.NotFoundAsync(ct);
        else if (result.Error is not null) ThrowError(result.Error);
        else await Send.OkAsync(PlcResponse.From(result.Plc!), ct);
    }
}

public sealed class DeletePlcEndpoint(PlcManager plcs) : Endpoint<PlcIdRequest>
{
    public override void Configure()
    {
        Delete("/{id:guid}");
        Group<PlcsGroup>();
        Summary(s => s.Summary = "刪除 PLC");
    }

    public override async Task HandleAsync(PlcIdRequest req, CancellationToken ct)
    {
        if (plcs.Remove(req.Id)) await Send.NoContentAsync(ct);
        else await Send.NotFoundAsync(ct);
    }
}

public sealed class SetCncStateEndpoint(PlcManager plcs) : Endpoint<SetCncStateRequest, PlcResponse>
{
    public override void Configure()
    {
        Post("/{id:guid}/cnc-state");
        Group<PlcsGroup>();
        Summary(s =>
        {
            s.Summary = "切換 CNC 的加工狀態";
            s.Description = "所有連動的點位一起改變；切換為 Alarm 時可用 alarmCode 選擇警報，並立即發送一次。不是 CNC 的類別回 400。";
            s.ExampleRequest = new SetCncStateRequest { State = CncState.Alarm, AlarmCode = "SP9001" };
        });
    }

    public override async Task HandleAsync(SetCncStateRequest req, CancellationToken ct)
    {
        if (req.State is not { } state)
        {
            ThrowError("請指定 state");
            return;
        }
        var result = plcs.SetCncState(req.Id, state, req.AlarmCode);
        if (result.NotFound) await Send.NotFoundAsync(ct);
        else if (result.Error is not null) ThrowError(result.Error);
        else await Send.OkAsync(PlcResponse.From(result.Plc!), ct);
    }
}

/// <summary>RUN / STOP 與發送開關共用邏輯</summary>
public abstract class ControlPlcEndpoint(string action, string summary, string description,
    Func<Guid, PlcSnapshot?> apply) : Endpoint<PlcIdRequest, PlcResponse>
{
    public override void Configure()
    {
        Post($"/{{id:guid}}/{action}");
        Group<PlcsGroup>();
        Summary(s =>
        {
            s.Summary = summary;
            s.Description = description;
        });
    }

    public override async Task HandleAsync(PlcIdRequest req, CancellationToken ct)
    {
        if (apply(req.Id) is { } p) await Send.OkAsync(PlcResponse.From(p), ct);
        else await Send.NotFoundAsync(ct);
    }
}

public sealed class RunPlcEndpoint(PlcManager plcs) : ControlPlcEndpoint(
    "run", "切換為 RUN", "點位的值從目前的值繼續變化。", id => plcs.SetRunning(id, true));

public sealed class StopPlcEndpoint(PlcManager plcs) : ControlPlcEndpoint(
    "stop", "切換為 STOP", "點位的值不再變化，仍會持續發送。", id => plcs.SetRunning(id, false));

public sealed class EnablePlcEndpoint(PlcManager plcs) : ControlPlcEndpoint(
    "enable", "開啟發送", "立即發送一次，之後依間隔發送。", id => plcs.SetPublishing(id, true));

public sealed class DisablePlcEndpoint(PlcManager plcs) : ControlPlcEndpoint(
    "disable", "停止發送", "模擬通訊中斷：不再發送，但 RUN 中的點位仍會繼續變化。", id => plcs.SetPublishing(id, false));
