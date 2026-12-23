namespace SimulatorWeb.Tests;

public class BrokerApiTests : ApiTest
{
    private const string Secret = "not-a-real-secret";

    private async Task<string> AddBroker() => Text(await Post("/api/mqtt-brokers", 201,
        new { name = "B2", host = "127.0.0.1", username = "user", password = Secret, defaultTopicPrefix = "b2/line1" }), "id")!;

    [Fact]
    public async Task Tests_never_use_the_shared_broker()
    {
        var broker = Assert.Single((await GetJson("/api/mqtt-brokers")).EnumerateArray());

        Assert.Equal("127.0.0.1", Text(broker, "host"));
        Assert.False(broker.GetProperty("hasPassword").GetBoolean());
        Assert.False(broker.GetProperty("connected").GetBoolean());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/telemetry")]
    public async Task Menu_shows_how_many_brokers_are_disconnected_on_every_page(string url)
    {
        await AddBroker();

        Assert.Contains("MQTT 2 個斷線", System.Net.WebUtility.HtmlDecode(await Http.GetStringAsync(url)));
    }

    [Fact]
    public async Task Password_is_never_returned()
    {
        var id = await AddBroker();

        foreach (var url in new[] { "/api/mqtt-brokers", $"/api/mqtt-brokers/{id}", "/api/status" })
            Assert.DoesNotContain(Secret, await Http.GetStringAsync(url));
        Assert.True((await GetJson($"/api/mqtt-brokers/{id}")).GetProperty("hasPassword").GetBoolean());
    }

    [Fact]
    public async Task Update_without_password_keeps_it()
    {
        var id = await AddBroker();

        var broker = await Send(HttpMethod.Put, $"/api/mqtt-brokers/{id}", 200, new { port = 1884 });
        Assert.Equal(1884, broker.GetProperty("port").GetInt32());
        Assert.True(broker.GetProperty("hasPassword").GetBoolean());

        broker = await Send(HttpMethod.Put, $"/api/mqtt-brokers/{id}", 200, new { password = "" });
        Assert.False(broker.GetProperty("hasPassword").GetBoolean());
    }

    [Fact]
    public async Task New_items_use_the_default_prefix_of_the_chosen_broker()
    {
        var brokerId = await AddBroker();

        Assert.Equal("b2/line1/CNC-01",
            Text(await Post("/api/devices", 201, new { name = "CNC-01", brokerId }), "baseTopic"));
        Assert.Equal("b2/line1/finder/meter-01",
            Text(await Post("/api/power-analyzers", 201, new { name = "meter-01", brokerId }), "topic"));
    }

    [Fact]
    public async Task Broker_used_by_both_modules_cannot_be_deleted_until_freed()
    {
        var brokerId = await AddBroker();
        var device = Text(await Post("/api/devices", 201, new { brokerId }), "id");
        var loop = Text(await Post("/api/power-analyzers", 201, new { brokerId }), "id");

        Assert.Equal(2, (await GetJson($"/api/mqtt-brokers/{brokerId}")).GetProperty("deviceCount").GetInt32());
        Assert.Contains("還有 2 個設備、電流環、CNC 或 PLC 使用此連線",
            Text(await Send(HttpMethod.Delete, $"/api/mqtt-brokers/{brokerId}", 400), "detail"));

        await Send(HttpMethod.Delete, $"/api/devices/{device}", 204);
        await Send(HttpMethod.Delete, $"/api/power-analyzers/{loop}", 204);
        await Send(HttpMethod.Delete, $"/api/mqtt-brokers/{brokerId}", 204);
        await Send(HttpMethod.Get, $"/api/mqtt-brokers/{brokerId}", 404);
    }

    [Fact]
    public async Task Default_broker_cannot_be_changed_or_deleted()
    {
        await Send(HttpMethod.Put, $"/api/mqtt-brokers/{Guid.Empty}", 400, new { name = "X" });
        await Send(HttpMethod.Delete, $"/api/mqtt-brokers/{Guid.Empty}", 400);
    }

    [Fact]
    public async Task Invalid_or_unknown_broker_is_reported()
    {
        await AddBroker();

        Assert.Contains("已存在", Text(await Post("/api/mqtt-brokers", 400, new { name = "b2", host = "x" }), "detail"));
        await Post("/api/mqtt-brokers", 400, new { name = "B3" });
        await Send(HttpMethod.Put, $"/api/mqtt-brokers/{Guid.NewGuid()}", 404, new { name = "X" });
        await Send(HttpMethod.Delete, $"/api/mqtt-brokers/{Guid.NewGuid()}", 404);
    }

    [Fact]
    public async Task Brokers_survive_a_restart()
    {
        var id = await AddBroker();

        Restart();

        var broker = await GetJson($"/api/mqtt-brokers/{id}");
        Assert.Equal("B2", Text(broker, "name"));
        Assert.True(broker.GetProperty("hasPassword").GetBoolean());
    }

    [Fact]
    public async Task Legacy_brokers_api_still_works()
    {
        // 舊網址 /api/brokers 已有呼叫端使用，改名後仍要能新增、查詢、編輯與刪除
        var id = Text(await Post("/api/brokers", 201, new { name = "B2", host = "127.0.0.1" }), "id");

        Assert.Equal(2, (await GetJson("/api/brokers")).GetArrayLength());
        Assert.Equal("B3", Text(await Send(HttpMethod.Put, $"/api/brokers/{id}", 200, new { name = "B3" }), "name"));
        Assert.Equal("B3", Text(await GetJson($"/api/mqtt-brokers/{id}"), "name")); // 新舊網址是同一份資料
        await Send(HttpMethod.Delete, $"/api/brokers/{id}", 204);
        await Send(HttpMethod.Get, $"/api/brokers/{id}", 404);
    }
}
