using Microsoft.Extensions.DependencyInjection;
using MqttBrokerManagement;

namespace DeviceSimulator.Persistence.Tests;

public sealed class ProductionRunStoreTests : DatabaseTest
{
    private static readonly Guid Source = Guid.NewGuid();

    private IProductionRunStore NewRunStore() => NewServices().GetRequiredService<IProductionRunStore>();
    private IProductionRunQuery NewQuery() => NewServices().GetRequiredService<IProductionRunQuery>();

    private static ProductionRunDefinition Run(int minute = 0, Guid? source = null, bool open = false, string name = "CNC-01") => new()
    {
        Id = Guid.NewGuid(), SourceType = ProductionSourceType.Cnc, SourceId = source ?? Source, SourceName = name, Program = "O1234",
        Status = open ? ProductionRunStatus.Paused : ProductionRunStatus.Finished, StartedAt = T0.AddMinutes(minute),
        EndedAt = open ? null : T0.AddMinutes(minute + 1), EndReason = open ? null : ProductionEndReason.DeviceDeleted,
        PartCountAtStart = 3, PartCount = 7, ActiveSeconds = 12.5, PausedSeconds = 3.25, AlarmCount = 2, EventCount = 2,
        Events =
        [
            new(1, ProductionEventType.Started, T0.AddMinutes(minute)),
            new(2, ProductionEventType.Paused, T0.AddMinutes(minute), ProductionPauseReason.Alarm, "SP9001", "過熱")
        ]
    };

    [Fact]
    public async Task Every_field_survives_and_open_runs_are_loaded_by_type()
    {
        var finished = Run();
        var open = Run(5, open: true);
        NewRunStore().Save([open, finished]);

        AssertSame(finished, await NewQuery().GetAsync(finished.Id));
        AssertSame(open with { Events = [] }, Assert.Single(NewRunStore().LoadOpen(ProductionSourceType.Cnc)));
        Assert.Empty(NewRunStore().LoadOpen(ProductionSourceType.Itri));
        Assert.Null(await NewQuery().GetAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Saving_again_updates_the_run_and_never_duplicates_events()
    {
        var run = Run(open: true);
        NewRunStore().Save([run]);
        NewRunStore().Save([run]); // 上次已寫入但沒有收到回應
        NewRunStore().Save([run with { PartCount = 9, EventCount = 3, Events = [new(3, ProductionEventType.Resumed, T0)] }]);

        var saved = await NewQuery().GetAsync(run.Id);
        Assert.Equal(9, saved!.PartCount);
        Assert.Equal([1, 2, 3], saved.Events.Select(e => e.Sequence));
    }

    [Fact]
    public void The_next_run_can_be_saved_together_with_the_end_of_the_previous_one()
    {
        var first = Run(open: true);
        NewRunStore().Save([first]);

        NewRunStore().Save([Run(5, open: true), first with { EndedAt = T0, Status = ProductionRunStatus.Finished, Events = [] }]);

        Assert.Equal(2, Count("production_runs"));
    }

    [Fact]
    public void One_rejected_run_does_not_block_the_others()
    {
        var bad = Run(name: new string('x', 101));

        Assert.ThrowsAny<Exception>(() => NewRunStore().Save([bad, Run(1), Run(2, open: true)]));

        Assert.Equal(2, Count("production_runs"));
    }

    [Fact]
    public async Task Runs_are_filtered_and_paged_newest_first()
    {
        var other = Guid.NewGuid();
        NewRunStore().Save([Run(0), Run(10), Run(20), Run(30, other, open: true, name: "B"), Run(5, other, name: "A")]);
        var query = NewQuery();
        async Task AssertMinutes(int[] expected, ProductionRunFilter f) =>
            Assert.Equal(expected, (await query.ListAsync(f)).Items.Select(r => (int)(r.StartedAt - T0).TotalMinutes));

        await AssertMinutes([30, 20, 10, 5, 0], new());
        await AssertMinutes([20, 10, 0], new(Source));
        await AssertMinutes([30], new(Status: ProductionRunStatus.Paused));
        await AssertMinutes([], new(SourceType: ProductionSourceType.Itri));
        await AssertMinutes([10, 5], new(From: T0.AddMinutes(5).ToOffset(TimeSpan.FromHours(8)), To: T0.AddMinutes(20)));
        await AssertMinutes([10, 5], new(Page: 2, PageSize: 2));
        Assert.Equal(5, (await query.ListAsync(new(Page: 2, PageSize: 2))).Total);
        Assert.Equal(["B", "CNC-01"], (await query.ListSourcesAsync()).Select(s => s.Name)); // 改名後顯示最近的名稱
    }

    [Fact]
    public async Task Production_is_summed_per_device_within_the_filter()
    {
        var other = Guid.NewGuid();
        NewRunStore().Save([Run(0), Run(10), Run(20), Run(5, other, name: "A"), Run(30, other, open: true, name: "B")]);
        var query = NewQuery();

        var all = await query.SummarizeAsync(new(PageSize: 1)); // 不受分頁影響
        Assert.Equal(
            [new(other, "B", 2, 14, 25, 6.5, 4), new(Source, "CNC-01", 3, 21, 37.5, 9.75, 6)],
            all.OrderBy(s => s.SourceName, StringComparer.Ordinal));
        Assert.Equal(1, Assert.Single(await query.SummarizeAsync(new(Source, From: T0.AddMinutes(10), To: T0.AddMinutes(20)))).Runs);
        Assert.Empty(await query.SummarizeAsync(new(From: T0.AddDays(1))));
    }
}
