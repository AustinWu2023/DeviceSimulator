using MqttBrokerManagement;

namespace SimulatorWeb.Endpoints.ProductionRuns;

/// <summary>篩選生產紀錄，全部可省略</summary>
public sealed class ListProductionRunsRequest
{
    /// <summary>設備 Id，已刪除的設備也可以查</summary>
    public Guid? SourceId { get; set; }

    /// <summary>設備種類：Itri、Cnc</summary>
    public ProductionSourceType? SourceType { get; set; }

    /// <summary>狀態：Running、Paused、Finished</summary>
    public ProductionRunStatus? Status { get; set; }

    /// <summary>開始時間不早於（ISO 8601，例：2026-01-01T00:00:00Z）</summary>
    public DateTimeOffset? From { get; set; }

    /// <summary>開始時間早於（ISO 8601）</summary>
    public DateTimeOffset? To { get; set; }

    /// <summary>第幾頁，從 1 開始</summary>
    public int Page { get; set; } = 1;

    /// <summary>每頁筆數，1～200，預設 50</summary>
    public int PageSize { get; set; } = ProductionRunFilter.DefaultPageSize;
}

public sealed class ProductionRunIdRequest
{
    /// <summary>生產紀錄 Id（路由參數）</summary>
    public Guid Id { get; set; }
}

/// <summary>一頁生產紀錄，最近開始的在最前面</summary>
/// <param name="Items">這一頁的紀錄</param>
/// <param name="Total">符合條件的總筆數</param>
/// <param name="Page">第幾頁</param>
/// <param name="PageSize">每頁筆數</param>
public sealed record ProductionRunListResponse(IReadOnlyList<ProductionRunResponse> Items, int Total, int Page, int PageSize);

/// <summary>一次生產。進行中的紀錄每 30 秒更新一次數值</summary>
/// <param name="Id">生產紀錄 Id</param>
/// <param name="SourceType">設備種類：Itri、Cnc</param>
/// <param name="SourceId">設備 Id，設備可能已被刪除</param>
/// <param name="SourceName">開始當時的設備名稱</param>
/// <param name="Program">加工程式名稱</param>
/// <param name="Status">狀態：Running、Paused、Finished</param>
/// <param name="StartedAt">開始時間</param>
/// <param name="EndedAt">結束時間，還沒結束時為 null</param>
/// <param name="EndReason">結束原因：Completed、DeviceDeleted</param>
/// <param name="PartCount">這次的產量</param>
/// <param name="ActiveSeconds">加工時間（秒）</param>
/// <param name="PausedSeconds">暫停時間（秒）</param>
/// <param name="AlarmCount">警報次數</param>
public record ProductionRunResponse(
    Guid Id, ProductionSourceType SourceType, Guid SourceId, string SourceName, string? Program, ProductionRunStatus Status,
    DateTimeOffset StartedAt, DateTimeOffset? EndedAt, ProductionEndReason? EndReason,
    int PartCount, double ActiveSeconds, double PausedSeconds, int AlarmCount)
{
    public static ProductionRunResponse From(ProductionRunDefinition r) => new(
        r.Id, r.SourceType, r.SourceId, r.SourceName, r.Program, r.Status, r.StartedAt, r.EndedAt, r.EndReason,
        r.PartCount, Math.Round(r.ActiveSeconds, 1), Math.Round(r.PausedSeconds, 1), r.AlarmCount);
}

/// <summary>一次生產與期間的所有事件</summary>
public sealed record ProductionRunDetailResponse : ProductionRunResponse
{
    private ProductionRunDetailResponse(ProductionRunResponse run, IReadOnlyList<ProductionEvent> events) : base(run) => Events = events;

    /// <summary>依發生順序排列</summary>
    public IReadOnlyList<ProductionEvent> Events { get; }

    public static ProductionRunDetailResponse FromDetail(ProductionRunDefinition r) => new(From(r), r.Events);
}
