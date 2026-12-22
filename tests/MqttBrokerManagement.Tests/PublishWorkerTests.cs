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

    private static MqttBrokerManager NewManager(int port, string clientIdPrefix = "mock-") => new(
        Microsoft.Extensions.Options.Options.Create(new MqttSettings { Host = "127.0.0.1", Port = port, ClientIdPrefix = clientIdPrefix }),
        new FakeStore(), new FakeLifetime(), NullLoggerFactory.Instance);

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "等待逾時");
            await Task.Delay(20);
        }
    }

    private sealed record TestJob() : PublishJob(Guid.NewGuid(), MqttBrokerManager.DefaultBrokerId, "dev")
    {
        public override IEnumerable<(string Topic, object Payload)> GetMessages() => [("dev/a", 1), ("dev/b", "x")];
    }

    private sealed class TestWorker(MqttBrokerManager brokers)
        : PublishWorker<TestJob>(brokers, TimeProvider.System, NullLogger.Instance)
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
