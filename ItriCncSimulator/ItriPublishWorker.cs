using ItriCncSimulator.Simulation;
using MqttBrokerManagement;

namespace ItriCncSimulator;

/// <summary>背景發送 ITRI 設備的模擬資料，流程見 <see cref="PublishWorker{TJob}"/></summary>
public sealed class ItriPublishWorker(
    ILogger<ItriPublishWorker> logger, MqttBrokerManager brokers, DeviceManager devices,
    ITelemetrySink telemetry, TimeProvider time)
    : PublishWorker<ItriPublishJob>(brokers, telemetry, time, logger)
{
    protected override string ModuleName => "ITRI 設備";

    protected override int CountSources() => devices.GetAll().Count;

    protected override IReadOnlyList<ItriPublishJob> TakeDueMessages(DateTimeOffset now) => devices.TakeDueMessages(now);

    protected override void ReportPublished(ItriPublishJob job, DateTimeOffset at, string? error) =>
        devices.ReportPublished(job.SourceId, job.Data, at, error);

    protected override void CheckpointIfDue(DateTimeOffset now) => devices.CheckpointIfDue(now);

    protected override void SaveAll() => devices.SaveAll();
}
