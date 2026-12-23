using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MqttBrokerManagement;

namespace Tests.Shared;

/// <summary>存在記憶體的存檔，Fail 為 true 時模擬資料庫中斷</summary>
internal sealed class MemoryStore<T>(Func<T, Guid> idOf) : IDefinitionStore<T>
{
    public Dictionary<Guid, T> Saved { get; } = [];
    public int SaveCount { get; private set; }
    public bool Fail { get; set; }

    public IReadOnlyList<T> Load() => [.. Saved.Values];

    public void Save(IReadOnlyCollection<T> items)
    {
        ThrowIfFailing();
        SaveCount++;
        foreach (var item in items) Saved[idOf(item)] = item;
    }

    public void Delete(Guid id)
    {
        ThrowIfFailing();
        Saved.Remove(id);
    }

    private void ThrowIfFailing()
    {
        if (Fail) throw new IOException("資料庫中斷");
    }
}

/// <summary>存在記憶體的生產紀錄，事件會累積，Fail 為 true 時模擬資料庫中斷</summary>
internal sealed class MemoryRunStore : IProductionRunStore
{
    private readonly Dictionary<Guid, ProductionRunDefinition> _saved = [];
    public bool Fail { get; set; }

    /// <summary>所有紀錄，最早開始的在最前面</summary>
    public IReadOnlyList<ProductionRunDefinition> Runs => [.. _saved.Values.OrderBy(r => r.StartedAt)];

    public IReadOnlyList<ProductionRunDefinition> LoadOpen(ProductionSourceType sourceType) =>
        [.. _saved.Values.Where(r => r.SourceType == sourceType && r.EndedAt is null).Select(r => r with { Events = [] })];

    public void Save(IReadOnlyCollection<ProductionRunDefinition> runs)
    {
        if (Fail) throw new IOException("資料庫中斷");
        foreach (var run in runs)
            _saved[run.Id] = run with { Events = [.. _saved.GetValueOrDefault(run.Id)?.Events ?? [], .. run.Events] };
    }
}

internal sealed class FakeLifetime : IHostApplicationLifetime
{
    public CancellationToken ApplicationStarted => CancellationToken.None;
    public CancellationToken ApplicationStopping => CancellationToken.None;
    public CancellationToken ApplicationStopped => CancellationToken.None;
    public void StopApplication() { }
}

/// <summary>由測試控制的時間</summary>
internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public DateTimeOffset Advance(double seconds) => _now = _now.AddSeconds(seconds);
}

internal static class TestBrokers
{
    /// <summary>沒有呼叫 Start，所以不會真的連線</summary>
    public static MqttBrokerManager Create(IDefinitionStore<BrokerDefinition>? store = null) => new(
        Microsoft.Extensions.Options.Options.Create(new MqttSettings { Host = "127.0.0.1" }),
        store ?? new MemoryStore<BrokerDefinition>(b => b.Id), new FakeLifetime(), NullLoggerFactory.Instance);

    public static Guid AddBroker(this MqttBrokerManager brokers, string name) =>
        brokers.Add(new BrokerInput(name, "127.0.0.1", 1883, null, null, false, "")).Broker!.Id;
}
