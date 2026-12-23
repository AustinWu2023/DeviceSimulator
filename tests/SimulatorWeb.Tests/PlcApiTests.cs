using System.Text.Json;

namespace SimulatorWeb.Tests;

public class PlcApiTests : ApiTest
{
    private async Task<string> AddPlc(string name = "plc-01") =>
        Text(await Post("/api/plcs", 201, new { name }), "id")!;

    [Fact]
    public async Task Create_uses_configured_defaults_and_sample_tags()
    {
        var plc = await Post("/api/plcs", 201, new { });

        Assert.Equal("test/line1/plc/plc-01", Text(plc, "topic"));
        Assert.Equal(5, plc.GetProperty("intervalSeconds").GetDouble());
        Assert.True(plc.GetProperty("running").GetBoolean());
        Assert.Equal(4, plc.GetProperty("tags").GetArrayLength());
    }

    [Fact]
    public async Task Custom_tags_return_typed_values()
    {
        var plc = await Post("/api/plcs", 201, new
        {
            tags = new object[]
            {
                new { name = "Run", dataType = "Bool", initialValue = "true" },
                new { name = "Speed", address = "D10", dataType = "Real", initialValue = "12.5" },
                new { name = "Count", dataType = "Int32", mode = "Increment", min = 5, max = 9 }, // 不帶起始值時從下限開始
                new { name = "Lot", dataType = "String", initialValue = "A-01" }
            }
        });

        var values = plc.GetProperty("values").EnumerateArray().Select(v => v.GetProperty("value")).ToList();
        Assert.Equal(JsonValueKind.True, values[0].ValueKind);
        Assert.Equal(12.5, values[1].GetDouble());
        Assert.Equal(5, values[2].GetInt32());
        Assert.Equal("A-01", values[3].GetString());
        Assert.Equal("D10", Text(plc.GetProperty("values")[1], "address"));
    }

    [Fact]
    public async Task Update_changes_only_the_given_fields()
    {
        var id = await AddPlc();

        var plc = await Send(HttpMethod.Put, $"/api/plcs/{id}", 200, new { intervalSeconds = 2 });

        Assert.Equal(2, plc.GetProperty("intervalSeconds").GetDouble());
        Assert.Equal("plc-01", Text(plc, "name"));
        Assert.Equal(4, plc.GetProperty("tags").GetArrayLength());
    }

    [Theory]
    [InlineData("stop", "running", false)]
    [InlineData("run", "running", true)]
    [InlineData("disable", "publishEnabled", false)]
    [InlineData("enable", "publishEnabled", true)]
    public async Task Plc_can_be_controlled(string action, string field, bool expected)
    {
        var plc = await Post($"/api/plcs/{await AddPlc()}/{action}", 200);
        Assert.Equal(expected, plc.GetProperty(field).GetBoolean());
    }

    [Fact]
    public async Task Invalid_requests_return_400_with_a_readable_reason()
    {
        await AddPlc();

        Assert.Contains("已被其他 PLC 使用", Text(await Post("/api/plcs", 400, new { name = "plc-01" }), "detail"));
        Assert.Contains("至少新增一個點位", Text(await Post("/api/plcs", 400, new { tags = Array.Empty<object>() }), "detail"));
        await Post("/api/plcs", 400, new { tags = new[] { new { name = "X", dataType = "Unknown" } } });
    }

    [Theory]
    [InlineData("Fanuc", "AbsoluteX", "Alarm", "True", "OT0506")]
    [InlineData("Mazak", "Xpos", "logic_cond", "FAULT", "113")]
    [InlineData("Sinumerik", "actToolEdgeCenterPos[1]", "chanAlarm", "2", "21614")]
    [InlineData("MitsubishiCnc", "WorkX", "Alarm", "True", "S03 0052")]
    public async Task Cnc_links_cnc_data_and_survives_a_restart(string category, string position, string alarmTag, string alarmValue, string alarmCode)
    {
        var plc = await Post("/api/plcs", 201, new { name = "cnc-01", category });
        var url = $"/api/plcs/{Text(plc, "id")}";
        Assert.Equal("Machining", Text(plc, "cncState"));
        Assert.Contains(plc.GetProperty("values").EnumerateArray(), v => Text(v, "name") == position);

        Assert.Equal("Alarm", Text(await Post($"{url}/cnc-state", 200, new { state = "Alarm", alarmCode }), "cncState"));
        Assert.Contains(alarmCode, Text(await Post($"{url}/cnc-state", 400, new { state = "Alarm", alarmCode = "9999" }), "detail"));
        await Post($"{url}/cnc-state", 400, new { });
        await Post($"{url}/cnc-state", 400, new { state = "Unknown" });
        Assert.Contains("不可變更", Text(await Send(HttpMethod.Put, url, 400, new { category = "Generic" }), "detail"));

        Restart();

        plc = await GetJson(url);
        Assert.Equal((category, "Alarm"), (Text(plc, "category"), Text(plc, "cncState")));
        var alarm = plc.GetProperty("values").EnumerateArray().Single(v => Text(v, "name") == alarmTag);
        Assert.Equal(alarmValue, alarm.GetProperty("value").ToString());
        Assert.Equal(alarmCode, Text(plc.GetProperty("activeAlarm"), "code"));
        Assert.Equal(["code", "number", "type", "message"], plc.GetProperty("activeAlarm").EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task Only_cnc_categories_have_a_cnc_state()
    {
        Assert.Contains("只有 FANUC", Text(await Post($"/api/plcs/{await AddPlc()}/cnc-state", 400, new { state = "Alarm" }), "detail"));
        await Post($"/api/plcs/{Guid.NewGuid()}/cnc-state", 404, new { state = "Alarm" });
    }

    [Fact]
    public async Task Unknown_or_deleted_plc_returns_404()
    {
        var url = $"/api/plcs/{await AddPlc()}";
        await Send(HttpMethod.Delete, url, 204);

        await Send(HttpMethod.Get, url, 404);
        await Send(HttpMethod.Put, url, 404, new { name = "X" });
        await Send(HttpMethod.Delete, url, 404);
        await Post($"{url}/run", 404);
    }

    [Fact]
    public async Task Plcs_survive_a_restart_and_count_in_status()
    {
        var id = await AddPlc();
        await Post($"/api/plcs/{id}/stop", 200);

        Restart();

        Assert.False((await GetJson($"/api/plcs/{id}")).GetProperty("running").GetBoolean());
        Assert.True(File.Exists(Path.Combine(DataDirectory, "plcs.json")));
        Assert.Equal(1, (await GetJson("/api/status")).GetProperty("plcCount").GetInt32());
    }

    [Fact]
    public async Task Topic_used_by_another_module_is_rejected()
    {
        await Post("/api/power-analyzers", 201, new { name = "x-01", topicPrefix = "shared" });

        var error = await Post("/api/plcs", 400, new { name = "x-01", topicPrefix = "shared" });

        Assert.Contains("已被其他電流環使用", Text(error, "detail"));
    }

    [Fact]
    public async Task Broker_used_by_a_plc_cannot_be_deleted()
    {
        var brokerId = Text(await Post("/api/mqtt-brokers", 201, new { name = "B2", host = "127.0.0.1" }), "id");
        await Post("/api/plcs", 201, new { brokerId });

        Assert.Contains("PLC", Text(await Send(HttpMethod.Delete, $"/api/mqtt-brokers/{brokerId}", 400), "detail"));
    }
}
