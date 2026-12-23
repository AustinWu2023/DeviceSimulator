namespace MqttBrokerManagement;

/// <summary>
/// 記錄每台設備實際發送的 Topic，避免不同模組在同一個 MQTT 連線發送到相同 Topic。
/// 有自己的鎖，而且不會呼叫任何 Manager，所以可以在 Manager 的鎖內使用，不會互相等待。
/// </summary>
public sealed class TopicRegistry
{
    private sealed record Claim(string Kind, Guid BrokerId, HashSet<string> Topics);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Claim> _claims = [];

    /// <summary>
    /// 登記設備使用的 Topic，並取代它原本的登記。已被其他設備使用時不做任何變更，回傳衝突的 Topic 與對方的種類。
    /// </summary>
    /// <param name="kind">設備種類，用於錯誤訊息（例：電流環）</param>
    public (string Topic, string Kind)? TryClaim(Guid ownerId, string kind, Guid brokerId, IEnumerable<string> topics)
    {
        var claim = new Claim(kind, brokerId, [.. topics]);
        lock (_gate)
        {
            if (Find(ownerId, brokerId, claim.Topics) is { } conflict) return conflict;
            _claims[ownerId] = claim;
            return null;
        }
    }

    /// <summary>還原存檔時使用：即使重複也登記，既有的設備照常運作。有重複時回傳衝突的對象</summary>
    public (string Topic, string Kind)? Restore(Guid ownerId, string kind, Guid brokerId, IEnumerable<string> topics)
    {
        var claim = new Claim(kind, brokerId, [.. topics]);
        lock (_gate)
        {
            var conflict = Find(ownerId, brokerId, claim.Topics);
            _claims[ownerId] = claim;
            return conflict;
        }
    }

    public bool IsTaken(Guid brokerId, IEnumerable<string> topics)
    {
        lock (_gate) return Find(null, brokerId, topics) is not null;
    }

    public void Release(Guid ownerId)
    {
        lock (_gate) _claims.Remove(ownerId);
    }

    private (string Topic, string Kind)? Find(Guid? exceptId, Guid brokerId, IEnumerable<string> topics)
    {
        foreach (var topic in topics)
            foreach (var (id, claim) in _claims)
                if (id != exceptId && claim.BrokerId == brokerId && claim.Topics.Contains(topic))
                    return (topic, claim.Kind);
        return null;
    }
}
