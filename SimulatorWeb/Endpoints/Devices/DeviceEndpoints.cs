using FastEndpoints;
using Microsoft.Extensions.Options;
using MqttBrokerManagement;
using ItriCncSimulator.Models;
using ItriCncSimulator.Options;
using ItriCncSimulator.Simulation;
using SimulatorWeb.Accounts;

namespace SimulatorWeb.Endpoints.Devices;

/// <summary>所有設備 API 共用：路由 /api/devices、Swagger 標籤、需要「管理設備」權限</summary>
public sealed class DevicesGroup : Group
{
    public DevicesGroup()
    {
        Configure("devices", ep =>
        {
            ep.Policies(Policies.ManageDevices);
            ep.Description(d => d.WithTags("Devices"));
        });
    }
}

public sealed class ListDevicesEndpoint(DeviceManager devices) : EndpointWithoutRequest<IReadOnlyList<DeviceResponse>>
{
    public override void Configure()
    {
        Get("/");
        Group<DevicesGroup>();
        Summary(s => s.Summary = "列出所有模擬設備");
    }

    public override Task HandleAsync(CancellationToken ct) =>
        Send.OkAsync(devices.GetAll().Select(DeviceResponse.From).ToList(), ct);
}

public sealed class GetDeviceEndpoint(DeviceManager devices) : Endpoint<DeviceIdRequest, DeviceResponse>
{
    public override void Configure()
    {
        Get("/{id:guid}");
        Group<DevicesGroup>();
        Summary(s => s.Summary = "取得單一設備");
    }

    public override async Task HandleAsync(DeviceIdRequest req, CancellationToken ct)
    {
        if (devices.Get(req.Id) is { } d) await Send.OkAsync(DeviceResponse.From(d), ct);
        else await Send.NotFoundAsync(ct);
    }
}

public sealed class CreateDeviceEndpoint(
    DeviceManager devices,
    MqttBrokerManager brokers,
    IOptions<WorkerOptions> worker) : Endpoint<CreateDeviceRequest, DeviceResponse>
{
    public override void Configure()
    {
        Post("/");
        Group<DevicesGroup>();
        Summary(s =>
        {
            s.Summary = "新增設備";
            s.Description = "新增後立即開始依間隔發送，初始為待機狀態（PartCount = 0）。";
            s.ExampleRequest = new CreateDeviceRequest
            {
                Name = "CNC-07",
                TopicPrefix = "factory/line1",
                IntervalSeconds = 1
            };
        });
    }

    public override async Task HandleAsync(CreateDeviceRequest req, CancellationToken ct)
    {
        var intervalMs = req.IntervalSeconds is { } sec ? PublishInterval.FromSeconds(sec) : worker.Value.IntervalMs;
        var brokerId = req.BrokerId ?? MqttBrokerManager.DefaultBrokerId;
        var prefix = req.TopicPrefix ?? brokers.Get(brokerId)?.DefaultTopicPrefix ?? "";
        var result = devices.Add(new DeviceSettings(req.Name ?? "", prefix, brokerId, intervalMs));
        if (result.Error is not null) ThrowError(result.Error);

        await Send.CreatedAtAsync<GetDeviceEndpoint>(
            new { id = result.Device!.Id }, DeviceResponse.From(result.Device), cancellation: ct);
    }
}

public sealed class UpdateDeviceEndpoint(DeviceManager devices) : Endpoint<UpdateDeviceRequest, DeviceResponse>
{
    public override void Configure()
    {
        Put("/{id:guid}");
        Group<DevicesGroup>();
        Summary(s =>
        {
            s.Summary = "編輯設備";
            s.Description = "修改名稱、Topic 前綴、MQTT 連線或發送間隔，不帶的欄位維持原值。生產狀態與 PartCount 不受影響。";
        });
    }

    public override async Task HandleAsync(UpdateDeviceRequest req, CancellationToken ct)
    {
        var current = devices.Get(req.Id);
        if (current is null)
        {
            await Send.NotFoundAsync(ct);
            return;
        }

        var result = devices.Update(req.Id, new DeviceSettings(
            req.Name ?? current.Name,
            req.TopicPrefix ?? current.TopicPrefix,
            req.BrokerId ?? current.BrokerId,
            req.IntervalSeconds is { } sec ? PublishInterval.FromSeconds(sec) : current.IntervalMs));

        if (result.NotFound) await Send.NotFoundAsync(ct);
        else if (result.Error is not null) ThrowError(result.Error);
        else await Send.OkAsync(DeviceResponse.From(result.Device!), ct);
    }
}

public sealed class DeleteDeviceEndpoint(DeviceManager devices) : Endpoint<DeviceIdRequest>
{
    public override void Configure()
    {
        Delete("/{id:guid}");
        Group<DevicesGroup>();
        Summary(s => s.Summary = "刪除設備");
    }

    public override async Task HandleAsync(DeviceIdRequest req, CancellationToken ct)
    {
        if (devices.Remove(req.Id)) await Send.NoContentAsync(ct);
        else await Send.NotFoundAsync(ct);
    }
}

/// <summary>生產控制（開始 / 暫停 / 結束）共用邏輯</summary>
public abstract class ControlDeviceEndpoint(DeviceManager devices) : Endpoint<DeviceIdRequest, DeviceResponse>
{
    protected DeviceManager Devices { get; } = devices;

    protected abstract DeviceSnapshot? Apply(Guid id);

    public override async Task HandleAsync(DeviceIdRequest req, CancellationToken ct)
    {
        if (Apply(req.Id) is { } d) await Send.OkAsync(DeviceResponse.From(d), ct);
        else await Send.NotFoundAsync(ct);
    }
}

public sealed class StartDeviceEndpoint(DeviceManager devices) : ControlDeviceEndpoint(devices)
{
    public override void Configure()
    {
        Post("/{id:guid}/start");
        Group<DevicesGroup>();
        Summary(s =>
        {
            s.Summary = "開始生產";
            s.Description = "每個發送間隔 PartCount +1，operatingstatus = 2（運行中）。已在生產中、或已停止發送時不做任何事。";
        });
    }

    protected override DeviceSnapshot? Apply(Guid id) => Devices.StartProduction(id);
}

public sealed class PauseDeviceEndpoint(DeviceManager devices) : ControlDeviceEndpoint(devices)
{
    public override void Configure()
    {
        Post("/{id:guid}/pause");
        Group<DevicesGroup>();
        Summary(s =>
        {
            s.Summary = "暫停生產";
            s.Description = "PartCount 停止累加並保留數值，operatingstatus = 1（暫停中）。不在生產中時不做任何事。";
        });
    }

    protected override DeviceSnapshot? Apply(Guid id) => Devices.PauseProduction(id);
}

public sealed class StopDeviceEndpoint(DeviceManager devices) : ControlDeviceEndpoint(devices)
{
    public override void Configure()
    {
        Post("/{id:guid}/stop");
        Group<DevicesGroup>();
        Summary(s =>
        {
            s.Summary = "生產結束";
            s.Description = "PartCount 歸零，operatingstatus = 0（準備就緒）。";
        });
    }

    protected override DeviceSnapshot? Apply(Guid id) => Devices.FinishProduction(id);
}

public sealed class RaiseAlarmEndpoint(DeviceManager devices) : Endpoint<RaiseAlarmRequest, DeviceResponse>
{
    public override void Configure()
    {
        Post("/{id:guid}/alarm");
        Group<DevicesGroup>();
        Summary(s =>
        {
            s.Summary = "觸發警報";
            s.Description = "alarmstatus = true，持續到解除為止；已有其他警報時換成新的。生產不會停止。已停止發送時不做任何事。";
            s.ExampleRequest = new RaiseAlarmRequest { Code = "2001" };
        });
    }

    public override async Task HandleAsync(RaiseAlarmRequest req, CancellationToken ct)
    {
        if (AlarmType.Find(req.Code) is not { } alarm)
        {
            ThrowError($"警報碼不正確，可用的警報碼：{string.Join("、", AlarmType.All.Select(a => a.Code))}");
            return;
        }
        if (devices.RaiseAlarm(req.Id, alarm) is { } d) await Send.OkAsync(DeviceResponse.From(d), ct);
        else await Send.NotFoundAsync(ct);
    }
}

public sealed class ClearAlarmEndpoint(DeviceManager devices) : ControlDeviceEndpoint(devices)
{
    public override void Configure()
    {
        Post("/{id:guid}/clear-alarm");
        Group<DevicesGroup>();
        Summary(s =>
        {
            s.Summary = "解除警報";
            s.Description = "alarmstatus = false，alarmhistory 保留原本的警報紀錄。沒有警報時不做任何事。";
        });
    }

    protected override DeviceSnapshot? Apply(Guid id) => Devices.ClearAlarm(id);
}

public sealed class EnableDeviceEndpoint(DeviceManager devices) : ControlDeviceEndpoint(devices)
{
    public override void Configure()
    {
        Post("/{id:guid}/enable");
        Group<DevicesGroup>();
        Summary(s =>
        {
            s.Summary = "開啟發送";
            s.Description = "恢復依間隔發送資料，生產狀態與 PartCount 不變。";
        });
    }

    protected override DeviceSnapshot? Apply(Guid id) => Devices.PowerOn(id);
}

public sealed class DisableDeviceEndpoint(DeviceManager devices) : ControlDeviceEndpoint(devices)
{
    public override void Configure()
    {
        Post("/{id:guid}/disable");
        Group<DevicesGroup>();
        Summary(s =>
        {
            s.Summary = "停止發送";
            s.Description = "模擬機台關機：送出最後一次 IsConnected = false 後不再發送。生產中會先暫停並保留 PartCount。";
        });
    }

    protected override DeviceSnapshot? Apply(Guid id) => Devices.PowerOff(id);
}
