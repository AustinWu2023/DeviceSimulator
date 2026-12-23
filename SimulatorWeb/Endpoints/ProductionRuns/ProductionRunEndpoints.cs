using FastEndpoints;
using MqttBrokerManagement;
using SimulatorWeb.Accounts;

namespace SimulatorWeb.Endpoints.ProductionRuns;

/// <summary>生產紀錄 API 共用：路由 /api/production-runs、Swagger 標籤、需要「歷史」權限。只能查詢</summary>
public sealed class ProductionRunsGroup : Group
{
    public ProductionRunsGroup()
    {
        Configure("production-runs", ep =>
        {
            ep.Policies(Policies.ViewHistory);
            ep.Description(d => d.WithTags("ProductionRuns"));
        });
    }
}

public sealed class ListProductionRunsEndpoint(IProductionRunQuery runs) : Endpoint<ListProductionRunsRequest, ProductionRunListResponse>
{
    public override void Configure()
    {
        Get("/");
        Group<ProductionRunsGroup>();
        Summary(s =>
        {
            s.Summary = "查詢生產紀錄";
            s.Description = "ITRI 設備與 CNC 的每次生產，可依設備、狀態與開始時間篩選。刪除設備後紀錄仍保留。";
        });
    }

    public override async Task HandleAsync(ListProductionRunsRequest req, CancellationToken ct)
    {
        if (req.PageSize is < 1 or > ProductionRunFilter.MaxPageSize)
            ThrowError($"pageSize 必須介於 1～{ProductionRunFilter.MaxPageSize}");
        if (req.Page < 1 || req.Page > int.MaxValue / req.PageSize) ThrowError("page 不正確");

        var result = await runs.ListAsync(
            new(req.SourceId, req.SourceType, req.Status, req.From, req.To, req.Page, req.PageSize), ct);
        await Send.OkAsync(new([.. result.Items.Select(ProductionRunResponse.From)], result.Total, req.Page, req.PageSize), ct);
    }
}

public sealed class GetProductionRunEndpoint(IProductionRunQuery runs) : Endpoint<ProductionRunIdRequest, ProductionRunDetailResponse>
{
    public override void Configure()
    {
        Get("/{id:guid}");
        Group<ProductionRunsGroup>();
        Summary(s => s.Summary = "取得單筆生產紀錄與期間的事件");
    }

    public override async Task HandleAsync(ProductionRunIdRequest req, CancellationToken ct)
    {
        if (await runs.GetAsync(req.Id, ct) is { } run) await Send.OkAsync(ProductionRunDetailResponse.FromDetail(run), ct);
        else await Send.NotFoundAsync(ct);
    }
}
