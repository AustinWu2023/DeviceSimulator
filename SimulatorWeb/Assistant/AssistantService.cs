using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Claims;
using DeviceSimulator.Persistence.Accounts;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OllamaSharp.Models;
using SimulatorWeb.Accounts;
using SimulatorWeb.Observability;

namespace SimulatorWeb.Assistant;

/// <summary>
/// 對話流程：把問題與可用的工具交給模型，執行它選的查詢，再請它整理成回答。
/// 模型的輸出一律視為不可信，查詢都經過 <see cref="AssistantTools"/> 檢查權限。
/// </summary>
public sealed class AssistantService(
    IChatClient model, AssistantTools tools, UserManager users, TimeProvider time, ContentCapture capture, ILogger<AssistantService> logger)
{
    public const int MaxToolCalls = 5;
    public const int MaxHistory = 10;
    private const int MaxConcurrent = 2;
    private const int MaxOutputTokens = 1000;
    private const int ContextTokens = 32768; // 10 次問答加上 5 次查詢結果
    private static readonly TimeSpan RenderInterval = TimeSpan.FromMilliseconds(50);

    private readonly IChatClient _model = model.WithTelemetry(capture);
    private readonly SemaphoreSlim _slots = new(MaxConcurrent);
    private readonly ConcurrentDictionary<Guid, bool> _asking = new();

    /// <summary>一次提問的時間上限，不含排隊</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>回答問題，過程與結果寫入 <paramref name="exchange"/>。失敗時不拋出例外</summary>
    /// <param name="history">之前的問答，由舊到新</param>
    /// <param name="onChange">內容更新時呼叫</param>
    /// <param name="stop">使用者按下停止，或離開網站</param>
    public async Task AskAsync(ClaimsPrincipal user, IEnumerable<AssistantExchange> history, AssistantExchange exchange, Action onChange, CancellationToken stop)
    {
        var elapsed = Stopwatch.StartNew();
        var userId = Guid.Empty;
        var (locked, hasSlot) = (false, false);
        Activity? trace = null;
        using var timeout = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop, timeout.Token);
        try
        {
            if (users.FindUser(user) is not { } account)
            {
                exchange.Error = "登入已失效，請重新登入。";
                return;
            }
            var allowed = await tools.AllowedAsync(user);
            if (allowed.Count == 0)
            {
                exchange.Error = "這個帳號不能使用 AI 助理。";
                return;
            }
            userId = account.Id;
            if (!(locked = _asking.TryAdd(userId, true)))
            {
                exchange.Error = "上一個問題還在回答，請等它完成後再問。";
                return;
            }

            trace = AssistantTracing.StartQuestion();
            if (capture.Enabled) trace?.SetTag("assistant.question.text", exchange.Question);
            exchange.Status = _slots.CurrentCount == 0 ? "其他人正在使用，排隊中…" : "思考中…";
            onChange();
            using (AssistantTracing.StartQueue()) await _slots.WaitAsync(stop);
            hasSlot = true;
            timeout.CancelAfter(Timeout);
            exchange.Status = "思考中…";
            onChange();

            var messages = Messages(account, allowed, history, exchange.Question);
            await AnswerAsync(user, messages, allowed, exchange, onChange, linked.Token);
            if (exchange.Answer.Length == 0) exchange.Error = "沒有得到回答，請換個方式再問一次。";
            logger.LogInformation("[AI] {Username} 的問題回答完成，{Elapsed} ms", account.Username, elapsed.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            exchange.Stopped = true;
            trace?.SetTag("assistant.stopped", true);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            exchange.Error = "回答花費的時間太長，已停止。請縮小範圍再問一次。";
            trace?.SetStatus(ActivityStatusCode.Error, "回答逾時");
            logger.LogWarning("[AI] 回答逾時（{Timeout} 秒）", Timeout.TotalSeconds);
        }
        catch (Exception ex)
        {
            exchange.Error = "AI 助理暫時無法使用，請稍後再試。設備與其他功能不受影響。";
            trace?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            logger.LogError(ex, "[AI] 無法取得回答");
        }
        finally
        {
            if (capture.Enabled) trace?.SetTag("assistant.answer.text", exchange.Answer);
            trace?.Dispose();
            if (hasSlot) _slots.Release();
            if (locked) _asking.TryRemove(userId, out _);
            exchange.Running = false;
            exchange.Status = "";
            onChange();
        }
    }

    private async Task AnswerAsync(ClaimsPrincipal user, List<ChatMessage> messages, IReadOnlyList<AssistantTool> allowed,
        AssistantExchange exchange, Action onChange, CancellationToken ct)
    {
        var reminded = false;
        for (var used = 0; ;)
        {
            var canQuery = used < MaxToolCalls;
            // 還沒查詢之前不顯示文字：模型可能沒有查詢就編造答案
            var calls = await ReadAsync(messages, canQuery ? allowed : [], exchange, used > 0 || reminded ? onChange : () => { }, ct);
            if (calls.Count == 0 && used == 0 && !reminded)
            {
                reminded = true;
                exchange.Answer = "";
                messages[0] = new(ChatRole.System, messages[0].Text + PromptGuard.MustQuery);
                continue;
            }
            if (calls.Count == 0 || !canQuery) return;

            exchange.Queried = true;
            exchange.Answer = ""; // 查詢之前說的話不是回答
            messages.Add(new(ChatRole.Assistant, [.. calls]));
            foreach (var call in calls)
            {
                if (used++ >= MaxToolCalls)
                {
                    messages.Add(ToolMessage(call, "已達查詢次數上限，請用現有的資料回答"));
                    continue;
                }
                var tool = allowed.FirstOrDefault(t => t.Function.Name == call.Name);
                var label = tool?.Label;
                exchange.Status = label is null ? "思考中…" : $"正在查詢{label}…";
                onChange();
                using var toolTrace = AssistantTracing.StartTool(tool?.Function.Name);
                var result = await tools.ExecuteAsync(user, call, ct);
                toolTrace?.SetTag("assistant.tool.has_data", result.Data is not null);
                if (result.Data is { } data) exchange.Add(new(data, time.GetUtcNow()));
                messages.Add(ToolMessage(call, result.Text));
            }
            exchange.Status = "整理回答中…";
            onChange();
        }
    }

    /// <summary>讀取一次模型的輸出，文字逐步寫入回答，並回傳要使用的工具</summary>
    private async Task<List<FunctionCallContent>> ReadAsync(List<ChatMessage> messages, IReadOnlyList<AssistantTool> available,
        AssistantExchange exchange, Action onChange, CancellationToken ct)
    {
        var options = new ChatOptions
        {
            Temperature = 0,
            MaxOutputTokens = MaxOutputTokens,
            Tools = [.. available.Select(t => t.Function)]
        };
        options.AddOllamaOption(OllamaOption.Think, false).AddOllamaOption(OllamaOption.NumCtx, ContextTokens);

        var calls = new List<FunctionCallContent>();
        var sinceRender = Stopwatch.StartNew();
        await foreach (var update in _model.GetStreamingResponseAsync(messages, options, ct))
        {
            calls.AddRange(update.Contents.OfType<FunctionCallContent>());
            if (update.Text.Length == 0) continue;
            exchange.Answer += update.Text;
            if (sinceRender.Elapsed < RenderInterval) continue;
            onChange();
            sinceRender.Restart();
        }
        exchange.Answer = exchange.Answer.Trim();
        return calls;
    }

    /// <summary>只帶入之前的問題與回答，不帶查詢結果，資料中的惡意內容不會一直留在對話裡</summary>
    private List<ChatMessage> Messages(UserSnapshot account, IReadOnlyList<AssistantTool> allowed, IEnumerable<AssistantExchange> history, string question)
    {
        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), time.LocalTimeZone);
        string[] unavailable = [.. tools.All.Except(allowed).Select(t => t.Label)];
        List<ChatMessage> messages = [new(ChatRole.System, PromptGuard.SystemPrompt(account.Role.ToText(), now, unavailable))];
        foreach (var past in history.Where(e => e.Completed).TakeLast(MaxHistory))
        {
            messages.Add(new(ChatRole.User, CleanQuestion(past.Question)));
            messages.Add(new(ChatRole.Assistant, PromptGuard.Clean(past.Answer, 2000, keepLineBreaks: true)));
        }
        messages.Add(new(ChatRole.User, CleanQuestion(question)));
        return messages;
    }

    private static string CleanQuestion(string text) => PromptGuard.Clean(text, PromptGuard.MaxQuestionLength, keepLineBreaks: true);

    private static ChatMessage ToolMessage(FunctionCallContent call, string text) =>
        new(ChatRole.Tool, [new FunctionResultContent(call.CallId, text)]);
}
