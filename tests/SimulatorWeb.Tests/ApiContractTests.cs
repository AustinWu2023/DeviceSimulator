using System.Net;
using System.Text.Json;

namespace SimulatorWeb.Tests;

/// <summary>
/// 固定對外的網址與欄位名稱。這裡的測試失敗，代表既有的呼叫端也會壞掉：
/// 確定要變更時，先通知使用者，再一起修改這裡與 docs/api.md。
/// </summary>
public class ApiContractTests : ApiTest
{
    [Fact]
    public async Task Routes_do_not_change()
    {
        var swagger = await GetJson("/swagger/v1/swagger.json");

        var routes = swagger.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(m => $"{m.Name.ToUpperInvariant()} {path.Name}"));

        Assert.Equal(
        [
            "DELETE /api/devices/{id}",
            "DELETE /api/mqtt-brokers/{id}",
            "DELETE /api/plcs/{id}",
            "DELETE /api/power-analyzers/{id}",
            "DELETE /api/users/{id}",
            "GET /api/auth/me",
            "GET /api/devices",
            "GET /api/devices/{id}",
            "GET /api/mqtt-brokers",
            "GET /api/mqtt-brokers/{id}",
            "GET /api/plcs",
            "GET /api/plcs/{id}",
            "GET /api/power-analyzers",
            "GET /api/power-analyzers/{id}",
            "GET /api/production-runs",
            "GET /api/production-runs/{id}",
            "GET /api/status",
            "GET /api/telemetry/{sourceId}",
            "GET /api/telemetry/{sourceId}/metrics",
            "GET /api/users",
            "POST /api/auth/change-password",
            "POST /api/auth/login",
            "POST /api/auth/logout",
            "POST /api/devices",
            "POST /api/devices/{id}/alarm",
            "POST /api/devices/{id}/clear-alarm",
            "POST /api/devices/{id}/disable",
            "POST /api/devices/{id}/enable",
            "POST /api/devices/{id}/pause",
            "POST /api/devices/{id}/start",
            "POST /api/devices/{id}/stop",
            "POST /api/mqtt-brokers",
            "POST /api/plcs",
            "POST /api/plcs/{id}/cnc-state",
            "POST /api/plcs/{id}/disable",
            "POST /api/plcs/{id}/enable",
            "POST /api/plcs/{id}/run",
            "POST /api/plcs/{id}/stop",
            "POST /api/power-analyzers",
            "POST /api/power-analyzers/{id}/disable",
            "POST /api/power-analyzers/{id}/enable",
            "POST /api/power-analyzers/{id}/off",
            "POST /api/power-analyzers/{id}/run",
            "POST /api/power-analyzers/{id}/standby",
            "POST /api/users",
            "POST /api/users/{id}/disable",
            "POST /api/users/{id}/enable",
            "POST /api/users/{id}/reset-password",
            "POST /api/users/{id}/unlock",
            "PUT /api/devices/{id}",
            "PUT /api/mqtt-brokers/{id}",
            "PUT /api/plcs/{id}",
            "PUT /api/power-analyzers/{id}",
            "PUT /api/users/{id}"
        ], routes.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Response_fields_do_not_change()
    {
        var device = await Post("/api/devices", 201, new { name = "CNC-01" });
        var loop = await Post("/api/power-analyzers", 201, new { name = "meter-01" });
        var plc = await Post("/api/plcs", 201, new { name = "plc-01" });
        var broker = await GetJson($"/api/mqtt-brokers/{Guid.Empty}");

        AssertFields(device, "id", "name", "topicPrefix", "baseTopic", "brokerId", "brokerName", "intervalSeconds",
            "state", "partCount", "publishEnabled", "activeAlarm", "lastPublishedAt", "lastError", "lastMessages");
        AssertFields(loop, "id", "name", "topicPrefix", "topic", "brokerId", "brokerName", "intervalSeconds",
            "voltage", "runningCurrent", "standbyCurrent", "reversed", "state", "publishEnabled", "totalEnergy",
            "lastPublishedAt", "lastError", "lastMessage");
        AssertFields(plc, "id", "name", "category", "topicPrefix", "topic", "brokerId", "brokerName", "intervalSeconds",
            "tags", "running", "cncState", "activeAlarm", "publishEnabled", "values", "lastPublishedAt", "lastError", "lastMessage");
        AssertFields(plc.GetProperty("tags")[0], "name", "address", "dataType", "mode", "initialValue", "min", "max", "step", "signal");
        AssertFields(plc.GetProperty("values")[0], "name", "address", "value");
        AssertFields(broker, "id", "name", "host", "port", "username", "hasPassword", "useTls", "allowUntrustedCertificate", "defaultTopicPrefix",
            "isSystem", "connected", "lastError", "connectedSince", "deviceCount");
        AssertFields(await GetJson("/api/status"), "brokersConnected", "brokersTotal", "brokers",
            "defaultIntervalSeconds", "deviceCount", "runningCount", "currentLoopCount", "plcCount");
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/?tab=power-analyzers")]
    [InlineData("/?tab=current-loops")] // 舊網址，大螢幕可能還在用
    [InlineData("/?tab=cncs")]
    [InlineData("/?tab=plcs")]
    [InlineData("/itri-devices")]
    [InlineData("/power-analyzers")]
    [InlineData("/cncs")]
    [InlineData("/plcs")]
    [InlineData("/mqtt-brokers")]
    [InlineData("/users")]
    public async Task Pages_open(string url)
    {
        await Post("/api/devices", 201, new { name = "CNC-01" });
        await Post("/api/power-analyzers", 201, new { name = "meter-01" });
        await Post("/api/plcs", 201, new { name = "plc-01" });

        using var response = await Http.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("DeviceSimulator", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/cncs", "machine-a", "line-b")]
    [InlineData("/plcs", "line-b", "machine-a")]
    [InlineData("/?tab=cncs", "machine-a", "line-b")]
    [InlineData("/?tab=plcs", "line-b", "machine-a")]
    public async Task Cncs_and_plcs_are_listed_separately(string url, string shown, string hidden)
    {
        await Post("/api/plcs", 201, new { name = "machine-a", category = "Sinumerik" });
        await Post("/api/plcs", 201, new { name = "line-b", category = "S7" });

        var html = await Http.GetStringAsync(url);

        Assert.Contains(shown, html);
        Assert.DoesNotContain(hidden, html);
    }

    [Fact]
    public async Task Old_dashboard_url_redirects_to_home()
    {
        using var response = await Http.GetAsync("/dashboard");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location!.ToString());
    }

    [Theory]
    [InlineData("/current-loops", "/power-analyzers")]
    [InlineData("/brokers", "/mqtt-brokers")]
    public async Task Old_page_urls_redirect_to_new_ones(string oldUrl, string newUrl)
    {
        using var response = await Http.GetAsync(oldUrl);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(newUrl, response.Headers.Location!.ToString());
    }

    private static void AssertFields(JsonElement json, params string[] expected) =>
        Assert.Equal(expected, json.EnumerateObject().Select(p => p.Name));
}
