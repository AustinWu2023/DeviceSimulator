using FastEndpoints;
using MqttBrokerManagement;
using SimulatorWeb.Accounts;

namespace SimulatorWeb.Endpoints.Brokers;

/// <summary>新增 MQTT 連線</summary>
public sealed class CreateBrokerRequest
{
    /// <summary>連線名稱（不可重複）</summary>
    public string? Name { get; set; }

    /// <summary>主機名稱或 IP</summary>
    public string? Host { get; set; }

    /// <summary>Port，預設 1883</summary>
    public int? Port { get; set; }

    /// <summary>帳號</summary>
    public string? Username { get; set; }

    /// <summary>密碼</summary>
    public string? Password { get; set; }

    /// <summary>是否使用 TLS</summary>
    public bool? UseTls { get; set; }

    /// <summary>TLS 時不驗證伺服器憑證（自簽憑證用，有被冒充的風險），預設 false</summary>
    public bool? AllowUntrustedCertificate { get; set; }

    /// <summary>新增設備選擇此連線時預設帶入的 Topic 前綴</summary>
    public string? DefaultTopicPrefix { get; set; }
}

/// <summary>編輯 MQTT 連線，不帶的欄位維持原值</summary>
public sealed class UpdateBrokerRequest
{
    /// <summary>連線 Id（路由參數）</summary>
    public Guid Id { get; set; }

    /// <summary>連線名稱</summary>
    public string? Name { get; set; }

    /// <summary>主機名稱或 IP</summary>
    public string? Host { get; set; }

    /// <summary>Port</summary>
    public int? Port { get; set; }

    /// <summary>帳號（傳空字串代表清除帳號與密碼）</summary>
    public string? Username { get; set; }

    /// <summary>密碼（不帶則維持原密碼，傳空字串代表清除）</summary>
    public string? Password { get; set; }

    /// <summary>是否使用 TLS</summary>
    public bool? UseTls { get; set; }

    /// <summary>TLS 時不驗證伺服器憑證（自簽憑證用，有被冒充的風險），預設 false</summary>
    public bool? AllowUntrustedCertificate { get; set; }

    /// <summary>預設 Topic 前綴</summary>
    public string? DefaultTopicPrefix { get; set; }
}

/// <summary>只帶路由參數 Id 的請求</summary>
public sealed class BrokerIdRequest
{
    /// <summary>連線 Id（路由參數）</summary>
    public Guid Id { get; set; }
}

/// <summary>MQTT 連線（不含密碼）</summary>
/// <param name="Id">連線 Id，預設連線為 00000000-0000-0000-0000-000000000000</param>
/// <param name="Name">連線名稱</param>
/// <param name="Host">主機</param>
/// <param name="Port">Port</param>
/// <param name="Username">帳號</param>
/// <param name="HasPassword">是否設定了密碼</param>
/// <param name="UseTls">是否使用 TLS</param>
/// <param name="AllowUntrustedCertificate">TLS 時是否不驗證伺服器憑證</param>
/// <param name="DefaultTopicPrefix">預設 Topic 前綴</param>
/// <param name="IsSystem">是否為設定檔中的預設連線（不可透過 API 修改或刪除）</param>
/// <param name="Connected">目前是否已連線</param>
/// <param name="LastError">最近一次的連線錯誤</param>
/// <param name="ConnectedSince">本次連線成功的時間</param>
/// <param name="DeviceCount">使用此連線的 ITRI 設備、電流環、CNC 與 PLC 總數</param>
public sealed record BrokerResponse(
    Guid Id,
    string Name,
    string Host,
    int Port,
    string? Username,
    bool HasPassword,
    bool UseTls,
    bool AllowUntrustedCertificate,
    string DefaultTopicPrefix,
    bool IsSystem,
    bool Connected,
    string? LastError,
    DateTimeOffset? ConnectedSince,
    int DeviceCount)
{
    public static BrokerResponse From(BrokerSnapshot b, int deviceCount) => new(
        b.Id, b.Name, b.Host, b.Port, b.Username, b.HasPassword, b.UseTls, b.AllowUntrustedCertificate, b.DefaultTopicPrefix,
        b.IsSystem, b.IsConnected, b.LastError, b.ConnectedSince, deviceCount);
}

/// <summary>所有 MQTT 連線 API 共用：路由 /api/mqtt-brokers（舊網址 /api/brokers 由 Program.cs 改寫過來）、Swagger 標籤、需要「管理設備」權限</summary>
public sealed class BrokersGroup : Group
{
    public BrokersGroup()
    {
        Configure("mqtt-brokers", ep =>
        {
            ep.Policies(Policies.ManageDevices);
            ep.Description(d => d.WithTags("MqttBrokers"));
        });
    }
}

public sealed class ListBrokersEndpoint(MqttBrokerManager brokers, BrokerUsage usage)
    : EndpointWithoutRequest<IReadOnlyList<BrokerResponse>>
{
    public override void Configure()
    {
        Get("/");
        Group<BrokersGroup>();
        Summary(s => s.Summary = "列出所有 MQTT 連線（含連線狀態）");
    }

    public override Task HandleAsync(CancellationToken ct) =>
        Send.OkAsync(brokers.GetAll().Select(b => BrokerResponse.From(b, usage.CountByBroker(b.Id))).ToList(), ct);
}

public sealed class GetBrokerEndpoint(MqttBrokerManager brokers, BrokerUsage usage)
    : Endpoint<BrokerIdRequest, BrokerResponse>
{
    public override void Configure()
    {
        Get("/{id:guid}");
        Group<BrokersGroup>();
        Summary(s => s.Summary = "取得單一 MQTT 連線");
    }

    public override async Task HandleAsync(BrokerIdRequest req, CancellationToken ct)
    {
        if (brokers.Get(req.Id) is { } b) await Send.OkAsync(BrokerResponse.From(b, usage.CountByBroker(b.Id)), ct);
        else await Send.NotFoundAsync(ct);
    }
}

public sealed class CreateBrokerEndpoint(MqttBrokerManager brokers) : Endpoint<CreateBrokerRequest, BrokerResponse>
{
    public override void Configure()
    {
        Post("/");
        Group<BrokersGroup>();
        Summary(s =>
        {
            s.Summary = "新增 MQTT 連線";
            s.Description = "新增後會立即在背景連線，連線失敗會自動重試。";
            s.ExampleRequest = new CreateBrokerRequest
            {
                Name = "Line 2 Broker",
                Host = "broker.example.com",
                Port = 1883,
                Username = "user",
                Password = "password",
                UseTls = false,
                DefaultTopicPrefix = "factory/line2"
            };
        });
    }

    public override async Task HandleAsync(CreateBrokerRequest req, CancellationToken ct)
    {
        var result = brokers.Add(new BrokerInput(req.Name, req.Host, req.Port ?? 1883, req.Username, req.Password,
            req.UseTls ?? false, req.DefaultTopicPrefix, req.AllowUntrustedCertificate ?? false));
        if (result.Error is not null) ThrowError(result.Error);

        await Send.CreatedAtAsync<GetBrokerEndpoint>(
            new { id = result.Broker!.Id }, BrokerResponse.From(result.Broker, 0), cancellation: ct);
    }
}

public sealed class UpdateBrokerEndpoint(MqttBrokerManager brokers, BrokerUsage usage)
    : Endpoint<UpdateBrokerRequest, BrokerResponse>
{
    public override void Configure()
    {
        Put("/{id:guid}");
        Group<BrokersGroup>();
        Summary(s =>
        {
            s.Summary = "編輯 MQTT 連線";
            s.Description = "不帶的欄位維持原值，儲存後會用新設定重新連線。預設連線由設定檔管理，無法修改。";
        });
    }

    public override async Task HandleAsync(UpdateBrokerRequest req, CancellationToken ct)
    {
        var current = brokers.Get(req.Id);
        if (current is null)
        {
            await Send.NotFoundAsync(ct);
            return;
        }

        var result = brokers.Update(req.Id, new BrokerInput(
            req.Name ?? current.Name,
            req.Host ?? current.Host,
            req.Port ?? current.Port,
            req.Username ?? current.Username,
            req.Password,
            req.UseTls ?? current.UseTls,
            req.DefaultTopicPrefix ?? current.DefaultTopicPrefix,
            req.AllowUntrustedCertificate ?? current.AllowUntrustedCertificate));

        if (result.NotFound) await Send.NotFoundAsync(ct);
        else if (result.Error is not null) ThrowError(result.Error);
        else await Send.OkAsync(BrokerResponse.From(result.Broker!, usage.CountByBroker(req.Id)), ct);
    }
}

public sealed class DeleteBrokerEndpoint(MqttBrokerManager brokers, BrokerUsage usage) : Endpoint<BrokerIdRequest>
{
    public override void Configure()
    {
        Delete("/{id:guid}");
        Group<BrokersGroup>();
        Summary(s =>
        {
            s.Summary = "刪除 MQTT 連線";
            s.Description = "還有 ITRI 設備、電流環、CNC 或 PLC 使用此連線時無法刪除（回傳 400）。預設連線無法刪除。";
        });
    }

    public override async Task HandleAsync(BrokerIdRequest req, CancellationToken ct)
    {
        var result = brokers.Remove(req.Id, usage.CountByBroker);
        if (result.NotFound) await Send.NotFoundAsync(ct);
        else if (result.Error is not null) ThrowError(result.Error);
        else await Send.NoContentAsync(ct);
    }
}
