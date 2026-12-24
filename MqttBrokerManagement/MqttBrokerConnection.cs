using System.Text;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace MqttBrokerManagement;

/// <summary>
/// 一個 MQTT 連線：連線失敗或斷線時以指數回退自動重連，直到被 Dispose。
/// </summary>
internal sealed class MqttBrokerConnection : IAsyncDisposable
{
    // 超過這個時間還送不出去，視為連線已卡住
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(5);

    private readonly MqttClientOptions _options;
    private readonly CancellationTokenSource _cts;
    private readonly CancellationToken _stopping;
    private readonly ILogger _logger;
    private readonly MqttMetrics _metrics;
    private int _connecting; // 0/1，避免同時跑兩個重連迴圈
    private volatile IMqttClient _client; // 每次連線都換新的
    private DateTimeOffset? _connectedSince;

    public MqttBrokerConnection(BrokerDefinition definition, string clientIdPrefix, ILogger logger,
        MqttMetrics metrics, CancellationToken appStopping)
    {
        Definition = definition;
        _logger = logger;
        _metrics = metrics;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(appStopping);
        _stopping = _cts.Token;
        _options = BuildOptions(definition, clientIdPrefix);
        _client = CreateClient();
    }

    private IMqttClient CreateClient()
    {
        var client = new MqttFactory().CreateMqttClient();

        // 已連線後斷線才由這裡觸發重連；連線中的失敗由重試迴圈本身處理
        client.DisconnectedAsync += e =>
        {
            if (e.ClientWasConnected && client == _client && !_stopping.IsCancellationRequested)
            {
                LastError = $"連線中斷：{e.Reason}";
                _logger.LogWarning("[MQTT:{Name}] 連線中斷：{Reason}", Definition.Name, e.Reason);
                _metrics.ConnectionLost(Definition.Name);
                Start();
            }
            return Task.CompletedTask;
        };
        return client;
    }

    /// <summary>
    /// 換成新的 Client。剛連上就被斷線時，MQTTnet 的 Client 可能一直停在「連線/斷線處理中」，
    /// 之後再也連不上，所以每次連線都不沿用舊的。
    /// </summary>
    private IMqttClient ReplaceClient()
    {
        var old = _client;
        var client = CreateClient();
        _client = client;
        old.Dispose();
        return client;
    }

    public BrokerDefinition Definition { get; }
    public bool IsConnected => _client.IsConnected;
    public string? LastError { get; private set; }
    public DateTimeOffset? ConnectedSince => IsConnected ? _connectedSince : null;

    /// <summary>在背景開始連線（含重試），可重複呼叫</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _connecting, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try { await ConnectWithRetryAsync(_stopping); }
            finally { Interlocked.Exchange(ref _connecting, 0); }

            // 剛連上就斷線時，斷線事件可能在旗標清除前觸發而被略過，這裡再確認一次
            if (!_stopping.IsCancellationRequested && !_client.IsConnected) Start();
        });
    }

    private async Task ConnectWithRetryAsync(CancellationToken ct)
    {
        var backoff = 1;
        while (!ct.IsCancellationRequested && !_client.IsConnected)
        {
            var client = ReplaceClient();
            try
            {
                await client.ConnectAsync(_options, ct);
                _connectedSince = DateTimeOffset.UtcNow;
                LastError = null;
                _logger.LogInformation("[MQTT:{Name}] 已連線 mqtt://{Host}:{Port}",
                    Definition.Name, Definition.Host, Definition.Port);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                client.Dispose();
                return;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                _logger.LogWarning("[MQTT:{Name}] 無法連線 mqtt://{Host}:{Port}（{Error}），{Delay}s 後重試",
                    Definition.Name, Definition.Host, Definition.Port, ex.Message, backoff);
                try { await Task.Delay(TimeSpan.FromSeconds(backoff), ct); }
                catch (OperationCanceledException) { return; }
                backoff = Math.Min(backoff * 2, 30);
            }
        }
    }

    /// <summary>發送一則訊息。逾時會拋出 <see cref="TimeoutException"/> 並重新連線，避免卡住的 Broker 拖住其他設備</summary>
    public async Task PublishAsync(string topic, object payload, MqttQualityOfServiceLevel qos, bool retain,
        CancellationToken ct)
    {
        var msg = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(Encoding.UTF8.GetBytes(MqttPayload.Serialize(payload)))
            .WithQualityOfServiceLevel(qos)
            .WithRetainFlag(retain)
            .Build();

        var client = _client;
        try
        {
            await client.PublishAsync(msg, ct).WaitAsync(PublishTimeout, ct);
        }
        catch (TimeoutException)
        {
            var error = $"發送逾時（{PublishTimeout.TotalSeconds:0} 秒），重新連線";
            DropStalledClient(client, error);
            throw new TimeoutException(error);
        }
    }

    /// <summary>
    /// 丟棄卡住的 Client 並重連。不能只取消該次發送：封包可能只寫了一半，沿用同一條連線會讓後面的資料錯位。
    /// </summary>
    private void DropStalledClient(IMqttClient stalled, string error)
    {
        // 同一條連線可能有多則訊息同時逾時，只由第一個處理
        var replacement = CreateClient();
        if (Interlocked.CompareExchange(ref _client, replacement, stalled) != stalled)
        {
            replacement.Dispose();
            return;
        }

        LastError = error;
        _logger.LogWarning("[MQTT:{Name}] {Error}", Definition.Name, error);
        stalled.Dispose();
        if (_stopping.IsCancellationRequested) return;
        _metrics.ConnectionLost(Definition.Name);
        Start();
    }

    private static MqttClientOptions BuildOptions(BrokerDefinition d, string clientIdPrefix)
    {
        var builder = new MqttClientOptionsBuilder()
            .WithClientId($"{clientIdPrefix}{Guid.NewGuid():N}")
            .WithTcpServer(d.Host, d.Port)
            .WithCleanSession()
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30));

        if (!string.IsNullOrEmpty(d.Username))
            builder.WithCredentials(d.Username, d.Password);

        if (d.UseTls)
            builder.WithTlsOptions(o =>
            {
                o.UseTls();
                // 自簽憑證不在容器的信任清單內；使用者明確勾選時才接受任何憑證，
                // 連線仍加密，但無法確認對方是真的 Broker
                if (d.AllowUntrustedCertificate)
                    o.WithCertificateValidationHandler(_ => true);
            });

        return builder.Build();
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        try
        {
            if (_client.IsConnected) await _client.DisconnectAsync();
        }
        catch { /* ignore */ }
        _client.Dispose();
        _cts.Dispose();
    }
}
