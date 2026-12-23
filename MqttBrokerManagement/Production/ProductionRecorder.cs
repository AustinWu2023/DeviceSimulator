namespace MqttBrokerManagement;

/// <summary>
/// 依設備回報的狀況記錄每次生產，每台設備同時只有一筆進行中的紀錄。存檔失敗會記住並重試，已結束的也不會遺失。
/// 不是執行緒安全的，每個 Manager 各自建立一個，並在自己的鎖內使用。
/// </summary>
public sealed class ProductionRecorder
{
    private readonly IProductionRunStore _store;
    private readonly ProductionSourceType _type;
    private readonly PendingWrites<ProductionRun> _writes;
    private readonly Dictionary<Guid, ProductionRun> _open; // 設備 Id → 進行中的紀錄
    private readonly List<ProductionRun> _finished = [];    // 已結束、尚未存檔成功
    private readonly HashSet<ProductionRun> _changed = [];

    /// <param name="sourceIds">存檔中所有設備的 Id</param>
    public ProductionRecorder(IProductionRunStore store, ProductionSourceType type, IEnumerable<Guid> sourceIds, DateTimeOffset now, ILogger logger)
    {
        _store = store;
        _type = type;
        _writes = new(r => r.Id, logger, "ProductionRun");
        _open = store.LoadOpen(type).ToDictionary(d => d.SourceId, d => ProductionRun.Restore(d, now));

        // 設備已刪除、但來不及結束紀錄就關閉網站
        foreach (var id in _open.Keys.Except(sourceIds).ToList()) SourceDeleted(id, now);
    }

    /// <summary>回報設備目前的狀況。操作前後各回報一次，結束前的產量才不會遺失</summary>
    public void Observe(Guid sourceId, string sourceName, ProductionStatus status, DateTimeOffset now)
    {
        if (_open.TryGetValue(sourceId, out var run))
        {
            run.Observe(status, now);
            Track(run);
        }
        else if (ProductionRun.CanStart(status))
        {
            Track(_open[sourceId] = ProductionRun.Start(_type, sourceId, sourceName, status, now));
        }
    }

    /// <summary>設備被刪除，紀錄仍保留</summary>
    public void SourceDeleted(Guid sourceId, DateTimeOffset now)
    {
        if (!_open.TryGetValue(sourceId, out var run)) return;
        run.EndByDeletion(now);
        Track(run);
    }

    /// <summary>存檔有改變的紀錄，並補上先前失敗的</summary>
    public void Save()
    {
        _writes.Save(_changed, [.. _open.Values, .. _finished], runs =>
        {
            _store.Save([.. runs.Select(r => r.ToDefinition())]);
            foreach (var run in runs)
            {
                run.MarkSaved();
                _finished.Remove(run);
            }
        }, delete: _ => { }); // 生產紀錄不會刪除
        _changed.Clear();
    }

    private void Track(ProductionRun run)
    {
        _changed.Add(run);
        if (run.Status == ProductionRunStatus.Finished && _open.Remove(run.SourceId)) _finished.Add(run);
    }
}
