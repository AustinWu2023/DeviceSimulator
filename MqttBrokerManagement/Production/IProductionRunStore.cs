namespace MqttBrokerManagement;

/// <summary>生產紀錄的存檔，由主程式註冊實作</summary>
public interface IProductionRunStore
{
    /// <summary>尚未結束的紀錄，重新啟動後繼續累計</summary>
    IReadOnlyList<ProductionRunDefinition> LoadOpen(ProductionSourceType sourceType);

    /// <summary>新增或更新。重複存檔同一個事件時只會留下一筆，失敗後可以直接重試</summary>
    void Save(IReadOnlyCollection<ProductionRunDefinition> runs);
}

/// <summary>查詢生產紀錄。進行中的紀錄每 30 秒更新一次數值</summary>
public interface IProductionRunQuery
{
    /// <summary>符合條件的紀錄，最近開始的在最前面</summary>
    Task<ProductionRunPage> ListAsync(ProductionRunFilter filter, CancellationToken ct = default);

    /// <summary>符合條件的紀錄依設備加總，不受分頁影響。名稱為期間內最近一次生產時的名稱</summary>
    Task<IReadOnlyList<ProductionSummary>> SummarizeAsync(ProductionRunFilter filter, CancellationToken ct = default);

    /// <summary>單筆紀錄與所有事件，找不到時回傳 null</summary>
    Task<ProductionRunDefinition?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>有生產紀錄的設備（包含已刪除的），名稱為最近一次生產時的名稱</summary>
    Task<IReadOnlyList<ProductionSource>> ListSourcesAsync(CancellationToken ct = default);
}

/// <param name="From">開始時間不早於</param>
/// <param name="To">開始時間早於</param>
/// <param name="Page">從 1 開始</param>
public sealed record ProductionRunFilter(
    Guid? SourceId = null, ProductionSourceType? SourceType = null, ProductionRunStatus? Status = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null, int Page = 1, int PageSize = ProductionRunFilter.DefaultPageSize)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;
}

public sealed record ProductionRunPage(IReadOnlyList<ProductionRunDefinition> Items, int Total);

/// <param name="Runs">生產次數</param>
public sealed record ProductionSummary(
    Guid SourceId, string SourceName, int Runs, int PartCount, double ActiveSeconds, double PausedSeconds, int AlarmCount);

public sealed record ProductionSource(Guid Id, ProductionSourceType Type, string Name);
