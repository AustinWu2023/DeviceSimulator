using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using DeviceSimulator.Persistence.Accounts;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using OllamaSharp;
using SimulatorWeb.Accounts;
using SimulatorWeb.Assistant;

namespace SimulatorWeb.Tests;

/// <summary>AI 助理的追蹤與指標。使用真正的 Ollama 用戶端，只有 HTTP 回應是假的</summary>
public sealed class AssistantTracingTests : ApiTest
{
    private const string CaptureVariable = "OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT";

    private readonly FakeOllama _ollama = new();
    private IChatClient? _client;

    protected override IChatClient Model => _client ??= new OllamaApiClient(
        new HttpClient(_ollama) { BaseAddress = new Uri("http://ollama.test") }, "test-model");

    private async Task<(AssistantExchange Exchange, Activity[] Traces, MetricRecorder Metrics)> Ask()
    {
        var traces = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == "DeviceSimulator.Assistant",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = traces.Enqueue
        };
        ActivitySource.AddActivityListener(listener);
        using var metrics = new MetricRecorder("DeviceSimulator.Assistant");
        // 即使有人用環境變數要求記錄內容，也不可以記錄
        Environment.SetEnvironmentVariable(CaptureVariable, "true");
        try
        {
            var service = Services.GetRequiredService<AssistantService>();
            var admin = AccountPrincipal.Create(Services.GetRequiredService<UserManager>().GetAll().Single(u => u.Username == "admin"));
            var exchange = new AssistantExchange("SECRET-question");
            await service.AskAsync(admin, [], exchange, () => { }, default);
            return (exchange, [.. traces], metrics);
        }
        finally
        {
            Environment.SetEnvironmentVariable(CaptureVariable, null);
        }
    }

    [Fact]
    public async Task A_question_is_one_trace_with_model_calls_tools_and_tokens()
    {
        _ollama.Reply("""{"role":"assistant","content":"","tool_calls":[{"function":{"name":"list_devices","arguments":{"nameContains":"SECRET-argument"}}},{"function":{"name":"SECRET-tool","arguments":{}}}]}""");
        _ollama.Reply("""{"role":"assistant","content":"SECRET-answer"}""");

        var (exchange, traces, metrics) = await Ask();

        Assert.Equal("SECRET-answer", exchange.Answer);
        var question = Assert.Single(traces, t => t.OperationName == "assistant.question");
        Assert.Null(question.ParentId);
        Assert.All(traces, t => Assert.Equal(question.TraceId, t.TraceId));
        Assert.Equal(2, traces.Count(t => t.DisplayName == "chat test-model"));
        Assert.Single(traces, t => t.OperationName == "execute_tool list_devices");
        Assert.Single(traces, t => t.OperationName == "execute_tool unknown");
        Assert.Equal([12, 12], metrics.Find("gen_ai.client.token.usage", ("gen_ai.token.type", "input")));
        Assert.Equal([7, 7], metrics.Find("gen_ai.client.token.usage", ("gen_ai.token.type", "output")));
        Assert.Equal(2, metrics.Find("gen_ai.client.operation.duration").Count);

        var recorded = string.Join("\n", traces.SelectMany(t => t.TagObjects.Concat(t.Events.SelectMany(e => e.Tags))
            .Select(x => $"{x.Key}={x.Value}").Append(t.DisplayName).Append(t.StatusDescription)));
        Assert.DoesNotContain("SECRET", recorded);
        Assert.DoesNotContain("admin", recorded);
    }

    [Fact]
    public async Task A_failed_model_call_marks_the_question_as_failed()
    {
        _ollama.Status = HttpStatusCode.InternalServerError;

        var (exchange, traces, _) = await Ask();

        Assert.NotNull(exchange.Error);
        Assert.Equal(ActivityStatusCode.Error, traces.Single(t => t.OperationName == "assistant.question").Status);
        Assert.Equal(ActivityStatusCode.Error, traces.Single(t => t.DisplayName == "chat test-model").Status);
    }

    private sealed class FakeOllama : HttpMessageHandler
    {
        private readonly Queue<string> _messages = new();
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public void Reply(string message) => _messages.Enqueue(message);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Status != HttpStatusCode.OK) return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent("{}") });
            const string head = "\"model\":\"test-model\",\"created_at\":\"2026-01-01T00:00:00Z\"";
            var body = $$"""{{{head}},"message":{{_messages.Dequeue()}},"done":false}""" + "\n"
                + $$"""{{{head}},"message":{"role":"assistant","content":""},"done":true,"done_reason":"stop","prompt_eval_count":12,"eval_count":7}""" + "\n";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/x-ndjson") });
        }
    }
}
