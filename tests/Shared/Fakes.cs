using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MqttBrokerManagement;

namespace Tests.Shared;

internal sealed class FakeStore : IBrokerStore
{
    public List<BrokerDefinition> Saved { get; private set; } = [];
    public IReadOnlyList<BrokerDefinition> Load() => [];
    public void Save(IEnumerable<BrokerDefinition> brokers) => Saved = [.. brokers];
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
    public static MqttBrokerManager Create() => new(
        Microsoft.Extensions.Options.Options.Create(new MqttSettings { Host = "127.0.0.1" }),
        new FakeStore(), new FakeLifetime(), NullLoggerFactory.Instance);

    public static Guid AddBroker(this MqttBrokerManager brokers, string name) =>
        brokers.Add(new BrokerInput(name, "127.0.0.1", 1883, null, null, false, "")).Broker!.Id;
}
