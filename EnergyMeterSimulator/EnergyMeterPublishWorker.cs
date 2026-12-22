using EnergyMeterSimulator.Simulation;
using MqttBrokerManagement;

namespace EnergyMeterSimulator;

/// <summary>背景發送電流環的讀值，流程見 <see cref="PublishWorker{TJob}"/></summary>
public sealed class EnergyMeterPublishWorker(
    ILogger<EnergyMeterPublishWorker> logger, MqttBrokerManager brokers, EnergyMeterManager meters, TimeProvider time)
    : PublishWorker<EnergyMeterPublishJob>(brokers, time, logger)
{
    protected override string ModuleName => "電流環";

    protected override int CountSources() => meters.GetAll().Count;

    protected override IReadOnlyList<EnergyMeterPublishJob> TakeDueMessages(DateTimeOffset now) => meters.TakeDueMessages(now);

    protected override void ReportPublished(EnergyMeterPublishJob job, DateTimeOffset at, string? error) =>
        meters.ReportPublished(job.SourceId, job.Data, at, error);

    protected override void CheckpointIfDue(DateTimeOffset now) => meters.CheckpointIfDue(now);

    protected override void SaveAll() => meters.SaveAll();
}
