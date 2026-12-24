using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using DeviceSimulator.Persistence.Accounts;
using DeviceSimulator.Telemetry;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using MqttBrokerManagement;
using SimulatorWeb.Accounts;
using SimulatorWeb.Assistant;
using SimulatorWeb.Observability;

namespace SimulatorWeb.Tests;

/// <summary>什麼情況才能把內容寫進追蹤</summary>
public sealed class ContentCaptureSettingTests
{
    private const string Local = "http://localhost:4317";

    [Theory]
    [InlineData("true", "Development", Local, null, true)]
    [InlineData("true", "Development", "http://127.0.0.1:4317", "http://[::1]:4317", true)]
    [InlineData(null, "Development", Local, null, false)]
    [InlineData("false", "Development", Local, null, false)]
    [InlineData("true", "Production", Local, null, false)]
    [InlineData("true", "Development", null, null, false)]
    [InlineData("true", "Development", "http://collector:4317", null, false)] // 部署的 dev 環境
    [InlineData("true", "Development", "http://localhost.example.com:4317", null, false)]
    [InlineData("true", "Development", Local, "http://collector:4317", false)]
    public void Content_is_captured_only_in_development_with_a_local_receiver(
        string? setting, string environment, string? endpoint, string? traces, bool expected)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Observability:CaptureContent"] = setting,
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = endpoint,
            ["OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"] = traces
        }).Build();

        var capture = ContentCapture.From(config, new FakeEnvironment(environment));

        Assert.Equal(expected, capture.Enabled);
        Assert.Equal(setting == "true" && !expected, capture.IgnoredReason is not null); // 有開啟卻無效時要說明原因
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

public abstract class ContentCaptureTestBase : ApiTest, IDisposable
{
    private readonly ConcurrentQueue<Activity> _traces = new();
    private readonly ActivityListener _listener;

    protected ContentCaptureTestBase()
    {
        _listener = new()
        {
            ShouldListenTo = s => s.Name.StartsWith("DeviceSimulator.") || s.Name == "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _traces.Enqueue
        };
        ActivitySource.AddActivityListener(_listener);
    }

    /// <summary>執行並取得期間所有的追蹤</summary>
    protected async Task<Activity[]> Record(Func<Task> action)
    {
        _traces.Clear();
        await action();
        await Task.Delay(100); // 請求的追蹤在回應送出之後才結束
        return [.. _traces];
    }

    protected static string AllText(IEnumerable<Activity> traces) =>
        string.Join("\n", traces.SelectMany(t => t.TagObjects.Select(x => $"{x.Key}={x.Value}").Append(t.DisplayName).Append(t.StatusDescription)));

    protected Task Ask(string question) => Services.GetRequiredService<AssistantService>().AskAsync(
        AccountPrincipal.Create(Services.GetRequiredService<UserManager>().GetAll().Single(u => u.Username == "admin")),
        [], new AssistantExchange(question), () => { }, default);

    public new void Dispose()
    {
        _listener.Dispose();
        base.Dispose();
    }
}

public sealed class ContentCaptureTests : ContentCaptureTestBase
{
    private const string Secret = "not-a-real-secret";

    protected override bool CaptureContent => true;
    protected override IChatClient Model => _model ??= new FakeModel();
    private FakeModel? _model;

    private static string? Tag(Activity trace, string name) => trace.GetTagItem(name) as string;

    [Fact]
    public async Task Api_requests_and_responses_are_recorded()
    {
        var trace = Assert.Single(await Record(() => Post("/api/devices", 201, new { name = "測試-CNC" })), t => Tag(t, "api.request.body") is not null);

        Assert.Equal("""{"name":"測試-CNC"}""", Tag(trace, "api.request.body"));
        Assert.Contains("測試-CNC", Tag(trace, "api.response.body"));

        trace = Assert.Single(await Record(() => GetJson("/api/production-runs?page=1&pageSize=5&token=abc")), t => Tag(t, "api.request.query") is not null);
        Assert.Equal("page=1&pageSize=5&token=***", Tag(trace, "api.request.query"));
    }

    [Fact]
    public async Task Passwords_of_mqtt_connections_are_masked()
    {
        var traces = await Record(() => Post("/api/mqtt-brokers", 201, new { name = "B2", host = "127.0.0.1", username = "user", password = Secret }));

        Assert.DoesNotContain(Secret, AllText(traces));
        Assert.Contains("\"password\":\"***\"", AllText(traces));
        Assert.Contains("\"hasPassword\":true", AllText(traces));

        // 內容不正確時也不能把原文寫進去
        traces = await Record(async () =>
        {
            using var body = new StringContent($"{{\"password\":\"{Secret}\",", Encoding.UTF8, "application/json");
            using var response = await Http.PostAsync("/api/mqtt-brokers", body);
            Assert.False(response.IsSuccessStatusCode);
        });
        Assert.DoesNotContain(Secret, AllText(traces));
    }

    [Fact]
    public async Task Accounts_are_never_recorded()
    {
        var created = "";
        var traces = await Record(async () =>
        {
            using var http = NewClient();
            (await LoginAsync(http, "admin", Password)).Dispose();
            (await http.PostAsJsonAsync("/API/Auth/Login", new { username = "SECRET-user", password = Secret })).Dispose();
            var user = await Post("/api/users", 201, new { username = "operator1", displayName = "SECRET-name", role = "Engineer" });
            created = Text(user, "password")!;
            await GetJson("/api/users");
        });

        Assert.Contains(traces, t => Tag(t, "url.path") == "/api/users");
        Assert.DoesNotContain(traces, t => t.TagObjects.Any(x => x.Key.StartsWith("api.")));
        foreach (var secret in new[] { Password, Secret, created, "SECRET" }) Assert.DoesNotContain(secret, AllText(traces));
    }

    [Fact]
    public async Task Long_content_is_truncated()
    {
        for (var i = 0; i < 20; i++) await Post("/api/devices", 201, new { name = $"CNC-{i:00}" });

        var trace = Assert.Single(await Record(() => GetJson("/api/devices")), t => Tag(t, "api.response.body") is not null);

        Assert.InRange(Tag(trace, "api.response.body")!.Length, 4096, 4200);
        Assert.Contains("只保留前 4096 字", Tag(trace, "api.response.body"));
    }

    [Fact]
    public async Task Too_large_requests_are_not_recorded_but_still_reach_the_api()
    {
        var traces = await Record(() => Post("/api/devices", 400, new { name = new string('x', 2 * 1024 * 1024) }));

        Assert.Contains("api.request.body=（超過 1 MB，不記錄）", AllText(traces));
    }

    [Fact]
    public async Task Questions_tool_calls_and_answers_are_recorded_without_the_user()
    {
        _model!.Calls("list_devices").Says("目前沒有設備在生產");

        var traces = await Record(() => Ask("哪些設備在生產？"));

        var question = Assert.Single(traces, t => t.OperationName == "assistant.question");
        Assert.Equal("哪些設備在生產？", Tag(question, "assistant.question.text"));
        Assert.Equal("目前沒有設備在生產", Tag(question, "assistant.answer.text"));
        var chats = traces.Where(t => t.DisplayName.StartsWith("chat")).ToList();
        Assert.Contains("list_devices", Tag(chats[0], "gen_ai.output.messages"));
        Assert.NotNull(Tag(chats[1], "gen_ai.input.messages"));
        Assert.DoesNotContain("admin", AllText(traces));
    }

    [Fact]
    public async Task Production_queries_record_conditions_and_count()
    {
        var id = Guid.Parse(Text(await Post("/api/devices", 201, new { name = "CNC-01" }), "id")!);
        var query = Services.GetRequiredService<IProductionRunQuery>();

        var trace = Assert.Single(await Record(() => query.ListAsync(new(id, From: DateTimeOffset.UnixEpoch))), t => t.OperationName == "query production_runs.list");

        Assert.Equal("CNC-01", Tag(trace, "query.device"));
        Assert.NotNull(Tag(trace, "query.from"));
        Assert.Null(Tag(trace, "query.to"));
        Assert.Equal(0, trace.GetTagItem("query.result.count"));
    }

    [Fact]
    public async Task Telemetry_queries_record_conditions_and_count()
    {
        Assert.IsType<TracedTelemetryQuery>(Services.GetRequiredService<ITelemetryQuery>());
        var query = new TracedTelemetryQuery(new FakeTelemetry(), _ => "meter-01");

        var traces = await Record(async () =>
        {
            await query.SummarizeAsync(Guid.NewGuid(), TelemetryMetric.Find("current_ma")!, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1), default);
            await Assert.ThrowsAsync<NotSupportedException>(() => query.GetSeriesAsync(
                Guid.NewGuid(), TelemetryMetric.Find("current_ma")!, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1), default));
        });

        var summary = Assert.Single(traces, t => t.OperationName == "query telemetry.summary");
        Assert.Equal(("meter-01", "電流", 100), (Tag(summary, "query.device"), Tag(summary, "query.metric"), summary.GetTagItem("query.result.count")));
        Assert.Equal(ActivityStatusCode.Error, Assert.Single(traces, t => t.OperationName == "query telemetry.series").Status);
    }
}

/// <summary>預設關閉時沒有任何內容</summary>
public sealed class ContentCaptureDisabledTests : ContentCaptureTestBase
{
    protected override IChatClient Model => _model ??= new FakeModel();
    private FakeModel? _model;

    [Fact]
    public async Task Nothing_is_recorded_by_default()
    {
        _model!.Calls("list_devices").Says("SECRET-answer");

        var traces = await Record(async () =>
        {
            await Post("/api/devices", 201, new { name = "SECRET-CNC" });
            await GetJson("/api/production-runs");
            await Ask("SECRET-question");
        });

        Assert.Contains(traces, t => t.OperationName == "assistant.question");
        Assert.DoesNotContain(traces, t => t.OperationName.StartsWith("query "));
        Assert.DoesNotContain("SECRET", AllText(traces));
    }
}
