using MqttBrokerManagement;

namespace DeviceSimulator.Telemetry;

/// <summary>
/// 背景寫入：每秒或滿 5,000 筆寫一次，失敗時保留並重試，間隔逐漸拉長到 30 秒。
/// 必須比各模組的背景發送先註冊：關閉的順序相反，才能寫完最後發送的資料。
/// </summary>
internal sealed class TelemetryWriter(TelemetryQueue queue, ITelemetryStore store, TimeProvider time, ILogger<TelemetryWriter> logger) : BackgroundService
{
    public const int BatchSize = 5_000;
    private static readonly TimeSpan BatchDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ShutdownLimit = TimeSpan.FromSeconds(5);

    private List<TelemetryEntry> _batch = []; // 已從佇列取出、尚未寫入
    private bool _prepared;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await WithRetryAsync(PrepareAsync, stoppingToken);
            logger.LogInformation("[Telemetry] 開始記錄設備數據：{Target}", store.Target);
            while (await queue.WaitAsync(stoppingToken))
            {
                if (queue.Count < BatchSize) await Task.Delay(BatchDelay, time, stoppingToken);
                _batch = queue.Take(BatchSize);
                await WithRetryAsync(WriteBatchAsync, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            await DrainAsync();
        }
    }

    private async Task PrepareAsync(CancellationToken ct)
    {
        await store.PrepareAsync(ct);
        _prepared = true;
    }

    private async Task WriteBatchAsync(CancellationToken ct)
    {
        if (_batch.Count == 0) return;
        try
        {
            await store.WriteAsync(_batch, ct);
        }
        catch (TelemetryRejectedException ex)
        {
            logger.LogError(ex, "[Telemetry] InfluxDB 拒絕部分數據，不再重試（這批共 {Count} 筆）", _batch.Count);
        }
        _batch = [];
    }

    private async Task WithRetryAsync(Func<CancellationToken, Task> action, CancellationToken ct)
    {
        var delay = BatchDelay;
        var failed = false;
        while (true)
        {
            try
            {
                await action(ct);
                if (failed) logger.LogInformation("[Telemetry] InfluxDB 已恢復");
                if (queue.TakeDropped() is > 0 and var dropped)
                    logger.LogWarning("[Telemetry] 等待寫入的數據太多，已丟棄最舊的 {Count} 筆", dropped);
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // 中斷期間只提醒一次，避免洗版
                if (!failed) logger.LogWarning("[Telemetry] 無法使用 InfluxDB，模擬與發送不受影響，稍後重試：{Error}", ex.Message);
                failed = true;
            }
            await Task.Delay(delay, time, ct);
            delay = delay * 2 < MaxRetryDelay ? delay * 2 : MaxRetryDelay;
        }
    }

    /// <summary>關閉前把剩下的寫完，最多等 5 秒，不重試</summary>
    private async Task DrainAsync()
    {
        using var limit = new CancellationTokenSource(ShutdownLimit);
        try
        {
            if (!_prepared && _batch.Count + queue.Count > 0) await PrepareAsync(limit.Token);
            while (_batch.Count > 0 || (_batch = queue.Take(BatchSize)).Count > 0) await WriteBatchAsync(limit.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning("[Telemetry] 關閉前有 {Count} 筆數據來不及寫入：{Error}", _batch.Count + queue.Count, ex.Message);
        }
    }
}
