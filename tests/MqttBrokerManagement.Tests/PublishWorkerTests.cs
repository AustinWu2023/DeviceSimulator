using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using MQTTnet;
using MQTTnet.Server;

namespace MqttBrokerManagement.Tests;

/// <summary>連到本機的測試用 MQTT Broker（在測試程式內執行），驗證實際的連線與發送</summary>
public sealed class PublishWorkerTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly int _port = FreePort();
    private MqttServer _server = null!;

    public async Task InitializeAsync()
    {
        var factory = new MqttFactory();
        _server = factory.CreateMqttServer(factory.CreateServerOptionsBuilder()
            .WithDefaultEndpoint()
            .WithDefaultEndpointBoundIPAddress(IPAddress.Loopback)
            .WithDefaultEndpointPort(_port)
            .Build());
        await _server.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _server.StopAsync();
        _server.Dispose();
    }

    [Fact]
    public async Task Sends_every_message_and_saves_on_stop()
    {
        var topics = new ConcurrentBag<string>();
        _server.InterceptingPublishAsync += e =>
        {
            topics.Add(e.ApplicationMessage.Topic);
            return Task.CompletedTask;
        };
        await using var brokers = NewManager(_port);
        var worker = new TestWorker(brokers);

        await worker.StartAsync(CancellationToken.None);
        await WaitUntil(() => worker.Errors.Contains(null) && topics.Contains("dev/b"));
        await worker.StopAsync(CancellationToken.None);

        Assert.Contains("dev/a", topics);
        Assert.Equal(1, worker.SaveAllCount);
    }

    [Fact]
    public async Task Reports_an_error_when_the_broker_is_not_connected()
    {
        await using var brokers = NewManager(FreePort());
        var worker = new TestWorker(brokers);

        await worker.StartAsync(CancellationToken.None);
        await WaitUntil(() => !worker.Errors.IsEmpty);
        await worker.StopAsync(CancellationToken.None);

        Assert.All(worker.Errors, e => Assert.Contains("尚未連線", e));
    }

    [Fact]
    public async Task Telemetry_is_recorded_whether_or_not_publishing_succeeds()
    {
        foreach (var (port, published) in new[] { (_port, true), (FreePort(), false) })
        {
            await using var brokers = NewManager(port);
            var sink = new MemorySink();
            var worker = new TestWorker(brokers, sink);

            await worker.StartAsync(CancellationToken.None);
            await WaitUntil(() => sink.Entries.Any(e => e.Published == published));
            await worker.StopAsync(CancellationToken.None);

            Assert.All(sink.Entries, e => Assert.Equal("t", e.Row.Table));
        }
    }

    [Fact]
    public async Task Uses_the_configured_client_id_prefix()
    {
        var clientId = "";
        _server.ClientConnectedAsync += e =>
        {
            clientId = e.ClientId;
            return Task.CompletedTask;
        };
        await using var brokers = NewManager(_port, "line1-");

        brokers.Start();
        await WaitUntil(() => clientId.Length > 0);

        Assert.StartsWith("line1-", clientId);
    }

    [Fact]
    public async Task Reconnects_even_when_dropped_right_after_connecting()
    {
        var connections = 0;
        _server.ClientConnectedAsync += e =>
        {
            // 前 20 次一連上就踢掉
            if (Interlocked.Increment(ref connections) <= 20)
                _ = _server.DisconnectClientAsync(e.ClientId, MQTTnet.Protocol.MqttDisconnectReasonCode.AdministrativeAction);
            return Task.CompletedTask;
        };
        await using var brokers = NewManager(_port);

        brokers.Start();
        await WaitUntil(() => connections > 20 && brokers.IsConnected(MqttBrokerManager.DefaultBrokerId));

        Assert.NotNull(brokers.Get(MqttBrokerManager.DefaultBrokerId)!.ConnectedSince);
    }

    [Fact]
    public async Task A_stalled_broker_times_out_and_does_not_block_the_others()
    {
        // 接受連線後就不再讀取資料的 Broker，送出的資料塞滿緩衝區後會卡住
        using var metrics = new MetricRecorder("DeviceSimulator.Mqtt");
        using var stalled = new TcpListener(IPAddress.Loopback, 0);
        stalled.Start();
        var accepted = new ConcurrentBag<TcpClient>();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var client = await stalled.AcceptTcpClientAsync();
                accepted.Add(client);
                _ = await client.GetStream().ReadAsync(new byte[1024]);
                await client.GetStream().WriteAsync(new byte[] { 0x20, 0x02, 0x00, 0x00 }); // CONNACK
            }
        });
        await using var brokers = NewManager(_port);
        var stalledId = brokers.Add(new BrokerInput("stalled", "127.0.0.1",
            ((IPEndPoint)stalled.LocalEndpoint).Port, null, null, false, "")).Broker!.Id;
        brokers.Start();
        await WaitUntil(() => brokers.IsConnected(stalledId) && brokers.IsConnected(MqttBrokerManager.DefaultBrokerId));
        var worker = new StallWorker(brokers, stalledId);

        await worker.StartAsync(CancellationToken.None);
        await WaitUntil(() => worker.StalledErrors.Any(e => e?.Contains("發送逾時") == true), seconds: 20);
        var sent = worker.HealthySent;
        await WaitUntil(() => worker.HealthySent > sent + 2);
        await WaitUntil(() => accepted.Count > 1); // 換新的連線重連
        await worker.StopAsync(CancellationToken.None);

        Assert.NotEmpty(metrics.Find("device_simulator.publish.count", ("broker", "stalled"), ("result", "failed")));
        Assert.Equal([1], metrics.Find("device_simulator.mqtt.connection.lost", ("broker", "stalled")));
        foreach (var client in accepted) client.Dispose();
    }

    [Fact]
    public async Task Publish_results_and_connection_state_are_reported_as_metrics()
    {
        using var metrics = new MetricRecorder("DeviceSimulator.Mqtt");
        await using var brokers = NewManager(_port);
        var offline = brokers.Add(new BrokerInput($"offline-{_port}", "127.0.0.1", FreePort(), null, null, false, "")).Broker!;
        var online = brokers.Add(new BrokerInput($"online-{_port}", "127.0.0.1", _port, null, null, false, "")).Broker!;
        brokers.Start();
        await WaitUntil(() => brokers.IsConnected(online.Id));
        var worker = new MetricWorker(brokers, $"模組-{_port} ", [offline.Id, online.Id]);

        await worker.StartAsync(CancellationToken.None);
        await WaitUntil(() => metrics.Find("device_simulator.publish.cycle.duration", ("module", $"模組-{_port}")).Count > 0);
        await worker.StopAsync(CancellationToken.None);
        metrics.Observe();

        var module = ("module", (object)$"模組-{_port}");
        Assert.NotEmpty(metrics.Find("device_simulator.publish.count", module, ("broker", online.Name), ("result", "success")));
        Assert.NotEmpty(metrics.Find("device_simulator.publish.duration", module, ("broker", online.Name), ("result", "success")));
        Assert.NotEmpty(metrics.Find("device_simulator.publish.count", module, ("broker", offline.Name), ("result", "skipped")));
        Assert.Empty(metrics.Find("device_simulator.publish.duration", module, ("broker", offline.Name)));
        Assert.Equal([1], metrics.Find("device_simulator.mqtt.connection.up", ("broker", online.Name)));
        Assert.Equal([0], metrics.Find("device_simulator.mqtt.connection.up", ("broker", offline.Name)));
    }

    [Fact]
    public async Task A_lost_connection_is_counted_once()
    {
        using var metrics = new MetricRecorder("DeviceSimulator.Mqtt");
        await using var brokers = NewManager(FreePort());
        var broker = brokers.Add(new BrokerInput($"lost-{_port}", "127.0.0.1", _port, null, null, false, "")).Broker!;
        brokers.Start();
        await WaitUntil(() => brokers.IsConnected(broker.Id));
        var since = brokers.Get(broker.Id)!.ConnectedSince;

        foreach (var client in await _server.GetClientsAsync()) await client.DisconnectAsync();
        await WaitUntil(() => brokers.Get(broker.Id)!.ConnectedSince is { } now && now != since);

        Assert.Equal([1], metrics.Find("device_simulator.mqtt.connection.lost", ("broker", broker.Name)));
    }

    private static MqttBrokerManager NewManager(int port, string clientIdPrefix = "mock-") => new(
        Microsoft.Extensions.Options.Options.Create(new MqttSettings { Host = "127.0.0.1", Port = port, ClientIdPrefix = clientIdPrefix }),
        new MemoryStore<BrokerDefinition>(b => b.Id), new FakeLifetime(), NullLoggerFactory.Instance);

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitUntil(Func<bool> condition, int? seconds = null)
    {
        var deadline = DateTime.UtcNow + (seconds is { } s ? TimeSpan.FromSeconds(s) : Timeout);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "等待逾時");
            await Task.Delay(20);
        }
    }

    private sealed record TestJob() : PublishJob(Guid.NewGuid(), MqttBrokerManager.DefaultBrokerId, "dev")
    {
        public override IEnumerable<(string Topic, object Payload)> GetMessages() => [("dev/a", 1), ("dev/b", "x")];
        public override IEnumerable<TelemetryRow> GetTelemetry() => [new("t", "dev", new Dictionary<string, object> { ["v"] = 1.0 })];
    }

    private sealed record StallJob(Guid Broker, string Payload) : PublishJob(Guid.NewGuid(), Broker, "dev")
    {
        public override IEnumerable<(string Topic, object Payload)> GetMessages() => [("dev/a", Payload)];
    }

    /// <summary>第一次同時發送到兩個 Broker，之後只發送到正常的那個</summary>
    private sealed class StallWorker(MqttBrokerManager brokers, Guid stalledId)
        : PublishWorker<StallJob>(brokers, new MemorySink(), TimeProvider.System, NullLogger.Instance)
    {
        private bool _stallSent;
        private int _healthySent;
        public ConcurrentBag<string?> StalledErrors { get; } = [];
        public int HealthySent => Volatile.Read(ref _healthySent);

        protected override string ModuleName => "測試";
        protected override int CountSources() => 2;

        protected override IReadOnlyList<StallJob> TakeDueMessages(DateTimeOffset now)
        {
            var healthy = new StallJob(MqttBrokerManager.DefaultBrokerId, "x");
            if (_stallSent) return [healthy];
            _stallSent = true;
            return [healthy, new StallJob(stalledId, new string('x', 50_000_000))];
        }

        protected override void ReportPublished(StallJob job, DateTimeOffset at, string? error)
        {
            if (job.Broker == stalledId) StalledErrors.Add(error);
            else if (error is null) Interlocked.Increment(ref _healthySent);
        }

        protected override void CheckpointIfDue(DateTimeOffset now) { }
        protected override void SaveAll() { }
    }

    private sealed record MetricJob(Guid Broker) : PublishJob(Guid.NewGuid(), Broker, "dev")
    {
        public override IEnumerable<(string Topic, object Payload)> GetMessages() => [("dev/a", 1)];
    }

    /// <summary>每次對每個 Broker 各發送一次</summary>
    private sealed class MetricWorker(MqttBrokerManager brokers, string module, Guid[] targets)
        : PublishWorker<MetricJob>(brokers, new MemorySink(), TimeProvider.System, NullLogger.Instance)
    {
        protected override string ModuleName => module;
        protected override int CountSources() => targets.Length;
        protected override IReadOnlyList<MetricJob> TakeDueMessages(DateTimeOffset now) => [.. targets.Select(t => new MetricJob(t))];
        protected override void ReportPublished(MetricJob job, DateTimeOffset at, string? error) { }
        protected override void CheckpointIfDue(DateTimeOffset now) { }
        protected override void SaveAll() { }
    }

    private sealed class MemorySink : ITelemetrySink
    {
        public ConcurrentBag<TelemetryEntry> Entries { get; } = [];
        public void Record(TelemetryEntry entry) => Entries.Add(entry);
    }

    private sealed class TestWorker(MqttBrokerManager brokers, MemorySink? sink = null)
        : PublishWorker<TestJob>(brokers, sink ?? new MemorySink(), TimeProvider.System, NullLogger.Instance)
    {
        public ConcurrentBag<string?> Errors { get; } = [];
        public int SaveAllCount { get; private set; }

        protected override string ModuleName => "測試";
        protected override int CountSources() => 1;
        protected override IReadOnlyList<TestJob> TakeDueMessages(DateTimeOffset now) => [new TestJob()];
        protected override void ReportPublished(TestJob job, DateTimeOffset at, string? error) => Errors.Add(error);
        protected override void CheckpointIfDue(DateTimeOffset now) { }
        protected override void SaveAll() => SaveAllCount++;
    }
}
