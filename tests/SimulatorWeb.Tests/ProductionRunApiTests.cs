namespace SimulatorWeb.Tests;

public class ProductionRunApiTests : ApiTest
{
    [Fact]
    public async Task Production_can_be_queried_after_restart_and_device_deletion()
    {
        var id = Text(await Post("/api/devices", 201, new { name = "CNC-01", intervalSeconds = 1 }), "id");
        await Post($"/api/devices/{id}/start", 200);
        Advance(10);
        await Post($"/api/devices/{id}/pause", 200);
        Restart();
        await Send(HttpMethod.Delete, $"/api/devices/{id}", 204);

        var list = await GetJson($"/api/production-runs?sourceId={id}&status=finished&from=2026-01-01T00:00:00Z");
        Assert.Equal(1, list.GetProperty("total").GetInt32());
        var run = list.GetProperty("items")[0];
        Assert.Equal(("CNC-01", "Itri", "DeviceDeleted"), (Text(run, "sourceName"), Text(run, "sourceType"), Text(run, "endReason")));
        Assert.Equal((10, 10.0), (run.GetProperty("partCount").GetInt32(), run.GetProperty("activeSeconds").GetDouble()));

        var detail = await GetJson($"/api/production-runs/{Text(run, "id")}");
        Assert.Equal(["Started", "Paused", "Finished"], detail.GetProperty("events").EnumerateArray().Select(e => Text(e, "type")));
        Assert.Equal("CNC-01", Text(detail, "sourceName"));
    }

    [Fact]
    public async Task Invalid_queries_are_rejected()
    {
        await Send(HttpMethod.Get, "/api/production-runs?pageSize=201", 400);
        await Send(HttpMethod.Get, "/api/production-runs?page=0", 400);
        await Send(HttpMethod.Get, "/api/production-runs?status=abc", 400);
        await Send(HttpMethod.Get, $"/api/production-runs/{Guid.NewGuid()}", 404);
    }

    [Fact]
    public async Task The_page_shows_recorded_runs()
    {
        var id = Text(await Post("/api/devices", 201, new { name = "Page-CNC" }), "id");
        await Post($"/api/devices/{id}/start", 200);

        Assert.Contains("Page-CNC", await Http.GetStringAsync("/production-runs"));
    }
}
