using MqttBrokerManagement;
using PlcSimulator.Simulation;

namespace PlcSimulator;

/// <summary>背景發送 PLC 的點位，流程見 <see cref="PublishWorker{TJob}"/></summary>
public sealed class PlcPublishWorker(
    ILogger<PlcPublishWorker> logger, MqttBrokerManager brokers, PlcManager plcs,
    ITelemetrySink telemetry, TimeProvider time)
    : PublishWorker<PlcPublishJob>(brokers, telemetry, time, logger)
{
    protected override string ModuleName => "PLC ";

    protected override int CountSources() => plcs.GetAll().Count;

    protected override IReadOnlyList<PlcPublishJob> TakeDueMessages(DateTimeOffset now) => plcs.TakeDueMessages(now);

    protected override void ReportPublished(PlcPublishJob job, DateTimeOffset at, string? error) =>
        plcs.ReportPublished(job.SourceId, job.Data, at, error);

    protected override void CheckpointIfDue(DateTimeOffset now) => plcs.CheckpointIfDue(now);

    protected override void SaveAll() => plcs.SaveAll();
}
