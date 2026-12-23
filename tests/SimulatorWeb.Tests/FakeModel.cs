using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace SimulatorWeb.Tests;

/// <summary>假的模型，依序執行每一輪的腳本，並記下收到的內容。腳本用完後回答「完成」</summary>
internal sealed class FakeModel : IChatClient
{
    private readonly Queue<Func<CancellationToken, Task<AIContent[]>>> _turns = new();

    public List<(List<ChatMessage> Messages, ChatOptions Options)> Requests { get; } = [];

    /// <summary>最後一次收到的所有文字，包含工具的結果</summary>
    public string LastInput => string.Join("\n", Requests[^1].Messages.SelectMany(m => m.Contents).Select(c =>
        c switch { TextContent t => t.Text, FunctionResultContent r => r.Result?.ToString(), _ => null }));

    public FakeModel Says(string text) => Then(_ => Task.FromResult<AIContent[]>([new TextContent(text)]));

    public FakeModel Calls(string tool, object? args = null) => Calls((tool, args));

    public FakeModel Calls(params (string Tool, object? Args)[] calls) => Then(_ => Task.FromResult<AIContent[]>(
        [.. calls.Select(c => new FunctionCallContent(Guid.NewGuid().ToString(), c.Tool, Arguments(c.Args)))]));

    public FakeModel Then(Func<CancellationToken, Task<AIContent[]>> turn)
    {
        _turns.Enqueue(turn);
        return this;
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        Requests.Add(([.. messages], options!));
        foreach (var content in _turns.TryDequeue(out var turn) ? await turn(ct) : [new TextContent("完成")])
            yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
    }

    // 與真正的模型相同，參數是 JsonElement
    private static Dictionary<string, object?> Arguments(object? args) =>
        System.Text.Json.JsonSerializer.SerializeToElement(args ?? new { }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
