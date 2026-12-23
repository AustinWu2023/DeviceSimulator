namespace MqttBrokerManagement;

/// <summary>
/// 執行存檔，並記住失敗的項目，下次存檔時一起重試。存檔失敗不影響模擬，資料仍在記憶體中，只記錄日誌。
/// 不是執行緒安全的，由使用它的 Manager 負責加鎖。
/// </summary>
internal sealed class PendingWrites<T>(Func<T, Guid> idOf, ILogger logger, string logTag) where T : class
{
    private readonly HashSet<Guid> _unsaved = [];
    private readonly HashSet<Guid> _undeleted = [];

    /// <param name="changed">這次要存的項目</param>
    /// <param name="all">目前所有項目，用來找出上次失敗的</param>
    public void Save(IEnumerable<T> changed, IEnumerable<T> all, Action<IReadOnlyCollection<T>> save, Action<Guid> delete)
    {
        RetryDeletes(delete);

        var items = changed.Union(all.Where(x => _unsaved.Contains(idOf(x)))).ToList();
        if (items.Count == 0) return;
        try
        {
            save(items);
            _unsaved.Clear();
        }
        catch (Exception ex)
        {
            _unsaved.UnionWith(items.Select(idOf));
            logger.LogError(ex, "[{Tag}] {Count} 筆存檔失敗，下次存檔時重試", logTag, items.Count);
        }
    }

    public void Delete(Guid id, Action<Guid> delete)
    {
        _unsaved.Remove(id);
        _undeleted.Add(id);
        RetryDeletes(delete);
    }

    private void RetryDeletes(Action<Guid> delete)
    {
        foreach (var id in _undeleted.ToList())
        {
            try
            {
                delete(id);
                _undeleted.Remove(id);
            }
            catch (Exception ex)
            {
                // 資料庫沒有回應時，其他筆也會失敗，不逐一等待逾時
                logger.LogError(ex, "[{Tag}] 刪除 {Id} 的存檔失敗，下次存檔時重試；在那之前重啟會再出現", logTag, id);
                return;
            }
        }
    }
}
