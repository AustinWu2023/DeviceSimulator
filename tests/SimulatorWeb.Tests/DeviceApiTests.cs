using System.Text.Json;

namespace SimulatorWeb.Tests;

public class DeviceApiTests : ApiTest
{
    private async Task<string> AddDevice(string name = "CNC-01") =>
        Text(await Post("/api/devices", 201, new { name }), "id")!;

    [Fact]
    public async Task Create_uses_configured_defaults()
    {
        var d = await Post("/api/devices", 201, new { });

        Assert.Equal("test/line1/Mock-CNC-01", Text(d, "baseTopic"));
        Assert.Equal(2, d.GetProperty("intervalSeconds").GetDouble());
        Assert.Equal("Idle", Text(d, "state"));
        Assert.Equal(Text(d, "name"), Text(await GetJson($"/api/devices/{Text(d, "id")}"), "name"));
    }

    [Fact]
    public async Task Update_changes_only_the_given_fields()
    {
        var id = await AddDevice();

        var d = await Send(HttpMethod.Put, $"/api/devices/{id}", 200, new { intervalSeconds = 1.5 });

        Assert.Equal(1.5, d.GetProperty("intervalSeconds").GetDouble());
        Assert.Equal("test/line1/CNC-01", Text(d, "baseTopic"));
    }

    [Fact]
    public async Task Production_controls_change_state_and_part_count()
    {
        var url = $"/api/devices/{await AddDevice()}";

        Assert.Equal("Running", Text(await Post($"{url}/start", 200), "state"));
        Advance(10);
        Assert.Equal(1, (await GetJson("/api/status")).GetProperty("runningCount").GetInt32());

        var paused = await Post($"{url}/pause", 200);
        Assert.Equal(("Paused", 5), (Text(paused, "state"), paused.GetProperty("partCount").GetInt32()));

        var stopped = await Post($"{url}/stop", 200);
        Assert.Equal(("Idle", 0), (Text(stopped, "state"), stopped.GetProperty("partCount").GetInt32()));

        Assert.False((await Post($"{url}/disable", 200)).GetProperty("publishEnabled").GetBoolean());
        Assert.True((await Post($"{url}/enable", 200)).GetProperty("publishEnabled").GetBoolean());
    }

    [Fact]
    public async Task Alarm_can_be_raised_and_cleared()
    {
        var url = $"/api/devices/{await AddDevice()}";

        var alarmed = await Post($"{url}/alarm", 200, new { code = "2001" });
        Assert.Equal("2001", Text(alarmed.GetProperty("activeAlarm"), "code"));
        Assert.Equal(JsonValueKind.Null, (await Post($"{url}/clear-alarm", 200)).GetProperty("activeAlarm").ValueKind);

        Assert.Contains("警報碼不正確", Text(await Post($"{url}/alarm", 400, new { code = "9999" }), "detail"));
    }

    [Fact]
    public async Task Invalid_requests_return_400_with_a_readable_reason()
    {
        await AddDevice();

        Assert.Contains("已被其他設備使用", Text(await Post("/api/devices", 400, new { name = "CNC-01" }), "detail"));
        Assert.Contains("發送間隔", Text(await Post("/api/devices", 400, new { intervalSeconds = 0 }), "detail"));
        Assert.Contains("找不到指定的 MQTT 連線",
            Text(await Post("/api/devices", 400, new { topicPrefix = "x", brokerId = Guid.NewGuid() }), "detail"));
    }

    [Fact]
    public async Task Unknown_or_deleted_device_returns_404()
    {
        var url = $"/api/devices/{await AddDevice()}";
        await Send(HttpMethod.Delete, url, 204);

        await Send(HttpMethod.Get, url, 404);
        await Send(HttpMethod.Put, url, 404, new { name = "X" });
        await Send(HttpMethod.Delete, url, 404);
        await Post($"{url}/start", 404);
        await Post($"{url}/alarm", 404, new { code = "2001" });
    }

    [Fact]
    public async Task Devices_survive_a_restart()
    {
        var id = await AddDevice();
        await Post($"/api/devices/{id}/start", 200);

        Restart();

        Assert.Equal("Running", Text(await GetJson($"/api/devices/{id}"), "state"));
        Assert.Single(Directory.GetFiles(Path.Combine(DataDirectory, "devices"), "*.json", SearchOption.AllDirectories));
    }
}
