namespace SimulatorWeb.Tests;

public class CurrentLoopApiTests : ApiTest
{
    private async Task<string> AddLoop(string name = "meter-01") =>
        Text(await Post("/api/power-analyzers", 201, new { name, initialEnergy = 100 }), "id")!;

    [Fact]
    public async Task Create_uses_configured_defaults()
    {
        var loop = await Post("/api/power-analyzers", 201, new { });

        Assert.Equal("test/line1/finder/meter-01", Text(loop, "topic"));
        Assert.Equal(4, loop.GetProperty("intervalSeconds").GetDouble());
        Assert.Equal(220, loop.GetProperty("voltage").GetDouble());
        Assert.Equal(10, loop.GetProperty("runningCurrent").GetDouble());
        Assert.Equal(1.5, loop.GetProperty("standbyCurrent").GetDouble());
        Assert.Equal("Standby", Text(loop, "state"));
    }

    [Fact]
    public async Task Update_changes_only_the_given_fields()
    {
        var id = await AddLoop();

        var loop = await Send(HttpMethod.Put, $"/api/power-analyzers/{id}", 200, new { runningCurrent = 20, reversed = true });

        Assert.Equal(20, loop.GetProperty("runningCurrent").GetDouble());
        Assert.True(loop.GetProperty("reversed").GetBoolean());
        Assert.Equal("meter-01", Text(loop, "name"));
        Assert.Equal(100, loop.GetProperty("totalEnergy").GetDouble());
    }

    [Theory]
    [InlineData("run", "Running")]
    [InlineData("standby", "Standby")]
    [InlineData("off", "Off")]
    public async Task Load_state_can_be_switched(string action, string expected)
    {
        Assert.Equal(expected, Text(await Post($"/api/power-analyzers/{await AddLoop()}/{action}", 200), "state"));
    }

    [Fact]
    public async Task Energy_keeps_accumulating_while_publishing_is_disabled()
    {
        var url = $"/api/power-analyzers/{await AddLoop()}";
        await Post($"{url}/run", 200);
        Assert.False((await Post($"{url}/disable", 200)).GetProperty("publishEnabled").GetBoolean());

        Advance(3600);

        var loop = await Post($"{url}/enable", 200);
        Assert.True(loop.GetProperty("publishEnabled").GetBoolean());
        Assert.True(loop.GetProperty("totalEnergy").GetDouble() > 100);
    }

    [Fact]
    public async Task Invalid_requests_return_400_with_a_readable_reason()
    {
        await AddLoop();

        Assert.Contains("已被其他電流環使用",
            Text(await Post("/api/power-analyzers", 400, new { name = "meter-01" }), "detail"));
        Assert.Contains("電流", Text(await Post("/api/power-analyzers", 400, new { runningCurrent = 500 }), "detail"));
    }

    [Fact]
    public async Task Unknown_or_deleted_loop_returns_404()
    {
        var url = $"/api/power-analyzers/{await AddLoop()}";
        await Send(HttpMethod.Delete, url, 204);

        await Send(HttpMethod.Get, url, 404);
        await Send(HttpMethod.Put, url, 404, new { name = "X" });
        await Send(HttpMethod.Delete, url, 404);
        await Post($"{url}/run", 404);
    }

    [Fact]
    public async Task Loops_survive_a_restart()
    {
        var id = await AddLoop();
        await Post($"/api/power-analyzers/{id}/run", 200);

        Restart();

        Assert.Equal("Running", Text(await GetJson($"/api/power-analyzers/{id}"), "state"));
        Assert.True(File.Exists(Path.Combine(DataDirectory, "current-loops.json")));
    }

    [Fact]
    public async Task Legacy_current_loops_api_still_works()
    {
        // 舊網址 /api/current-loops 已有呼叫端使用，改名後仍要能新增、查詢、操作與刪除
        var id = Text(await Post("/api/current-loops", 201, new { name = "meter-01" }), "id");

        Assert.Equal("meter-01", Text((await GetJson("/api/current-loops")).EnumerateArray().Single(), "name"));
        Assert.Equal("Running", Text(await Post($"/api/current-loops/{id}/run", 200), "state"));
        Assert.Equal(20, (await Send(HttpMethod.Put, $"/api/current-loops/{id}", 200, new { runningCurrent = 20 })).GetProperty("runningCurrent").GetDouble());
        Assert.Equal("Running", Text(await GetJson($"/api/power-analyzers/{id}"), "state")); // 新舊網址是同一份資料
        await Send(HttpMethod.Delete, $"/api/current-loops/{id}", 204);
        await Send(HttpMethod.Get, $"/api/current-loops/{id}", 404);
    }
}
