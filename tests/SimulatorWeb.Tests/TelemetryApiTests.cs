namespace SimulatorWeb.Tests;

public class TelemetryApiTests : ApiTest
{
    private static readonly string Url = $"/api/telemetry/{Guid.NewGuid()}";

    [Fact]
    public async Task Without_influxdb_queries_return_503_and_pages_still_open()
    {
        await Post("/api/devices", 201, new { name = "CNC-01" });

        await Send(HttpMethod.Get, $"{Url}/metrics", 503);
        await Send(HttpMethod.Get, $"{Url}?metric=part_count", 503);
        Assert.Contains("沒有設定 InfluxDB", await Http.GetStringAsync("/telemetry"));
    }

    [Theory]
    [InlineData("metric=nope")]
    [InlineData("metric=tag:")]
    [InlineData("")]
    [InlineData("metric=voltage&from=2026-01-01T00:00:00Z&to=2026-01-05T00:00:00Z")] // 超過 72 小時
    [InlineData("metric=voltage&from=2026-01-02T00:00:00Z&to=2026-01-01T00:00:00Z")]
    public async Task Invalid_queries_are_rejected(string query) => await Send(HttpMethod.Get, $"{Url}?{query}", 400);
}
