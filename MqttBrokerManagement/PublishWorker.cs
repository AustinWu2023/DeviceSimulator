namespace MqttBrokerManagement;

/// <summary>一次要發送的資料。一台設備一次可以發送多則訊息</summary>
/// <param name="SourceId">設備 Id</param>
/// <param name="Topic">設備的 Topic，用於日誌</param>
public abstract record PublishJob(Guid SourceId, Guid BrokerId, string Topic)
{
    /// <summary>實際要發送的 MQTT 訊息</summary>
    public abstract IEnumerable<(string Topic, object Payload)> GetMessages();

    /// <summary>這次發送要記錄的設備數據，預設不記錄</summary>
    public virtual IEnumerable<TelemetryRow> GetTelemetry() => [];
}

/// <summary>
/// 背景發送的共用流程（Template Method）：定時取出到期的資料、發送、回報結果、定期存檔，關閉時完整存檔。
/// 各模組只需實作抽象方法，提供自己的資料來源。
/// </summary>
public abstract class PublishWorker<TJob>(MqttBrokerManager brokers, ITelemetrySink telemetry, TimeProvider time, ILogger logger)
    : BackgroundService where TJob : PublishJob
{
    // 排程精度：每 200ms 檢查一次哪些設備到了發送時間
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(200);

    /// <summary>模組名稱，用於日誌與指標</summary>
    protected abstract string ModuleName { get; }

    protected abstract int CountSources();

    /// <summary>取出到了發送時間的資料，並排定下一次</summary>
    protected abstract IReadOnlyList<TJob> TakeDueMessages(DateTimeOffset now);

    /// <summary>回報發送結果，error 為 null 代表成功</summary>
    protected abstract void ReportPublished(TJob job, DateTimeOffset at, string? error);

    /// <summary>距離上次存檔夠久時，存檔記憶體中的累計值</summary>
    protected abstract void CheckpointIfDue(DateTimeOffset now);

    /// <summary>關閉時完整存檔目前狀態</summary>
    protected abstract void SaveAll();

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 所有 MQTT 連線在背景連線（含重試），連不上也不影響 Web UI 與模擬。可重複呼叫，各模組不需在意誰先啟動
        brokers.Start();
        logger.LogInformation("{Module}模擬啟動，共 {Count} 個", ModuleName, CountSources());

        using var timer = new PeriodicTimer(Tick);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var now = time.GetUtcNow();
                var started = time.GetTimestamp();
                var jobs = TakeDueMessages(now);
                if (jobs.Count > 0) await Task.WhenAll(jobs.Select(job => PublishAsync(job, now, stoppingToken)));
                CheckpointIfDue(now);
                if (jobs.Count > 0) brokers.Metrics.CycleCompleted(ModuleName.Trim(), time.GetElapsedTime(started));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 正常關閉
        }
        finally
        {
            SaveAll();
            logger.LogInformation("{Module}模擬已停止", ModuleName);
        }
    }

    private async Task PublishAsync(TJob job, DateTimeOffset createdAt, CancellationToken ct)
    {
        string? error = null;
        var result = MqttMetrics.Success;
        TimeSpan? duration = null;
        var broker = brokers.NameOf(job.BrokerId);
        if (!brokers.IsConnected(job.BrokerId))
        {
            error = $"MQTT「{broker}」尚未連線，略過發送";
            result = MqttMetrics.Skipped;
        }
        else
        {
            var started = time.GetTimestamp();
            try
            {
                // QoS 0、不保留
                await Task.WhenAll(job.GetMessages()
                    .Select(m => brokers.PublishAsync(job.BrokerId, m.Topic, m.Payload, ct: ct)));
                logger.LogDebug("已發送 {Topic}", job.Topic);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                error = $"發送失敗：{ex.Message}";
                result = MqttMetrics.Failed;
                logger.LogWarning(ex, "發送 {Topic} 失敗", job.Topic);
            }
            duration = time.GetElapsedTime(started);
        }
        brokers.Metrics.Published(ModuleName.Trim(), broker, result, duration);
        ReportPublished(job, time.GetUtcNow(), error);
        foreach (var row in job.GetTelemetry()) telemetry.Record(new(createdAt, job.SourceId, error is null, row));
    }
}
