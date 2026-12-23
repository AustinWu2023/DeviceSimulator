using System.Security.Claims;

namespace SimulatorWeb.Assistant;

/// <summary>
/// 一個瀏覽器分頁的對話，只存在記憶體，重新整理就清除。
/// 放在面板之外，切換頁面或關閉面板時對話仍會保留。
/// </summary>
public sealed class AssistantSession(IServiceProvider services) : IDisposable
{
    private const int MaxShown = 50;

    private readonly List<AssistantExchange> _exchanges = [];
    private CancellationTokenSource? _stop;

    public event Action? Changed;

    public bool Open { get; private set; }
    public IReadOnlyList<AssistantExchange> Exchanges => _exchanges;
    public bool Running => _stop is not null;

    public void Toggle()
    {
        Open = !Open;
        Changed?.Invoke();
    }

    public async Task AskAsync(ClaimsPrincipal user, string question)
    {
        question = question.Trim();
        if (question.Length is 0 or > PromptGuard.MaxQuestionLength || Running) return;

        var exchange = new AssistantExchange(question);
        AssistantExchange[] history = [.. _exchanges];
        _exchanges.Add(exchange);
        if (_exchanges.Count > MaxShown) _exchanges.RemoveAt(0);

        using var stop = _stop = new();
        try
        {
            await services.GetRequiredService<AssistantService>().AskAsync(user, history, exchange, () => Changed?.Invoke(), stop.Token);
        }
        finally
        {
            _stop = null;
            Changed?.Invoke();
        }
    }

    public void Stop() => _stop?.Cancel();

    /// <summary>清除對話，正在回答時一併停止</summary>
    public void Clear()
    {
        Stop();
        _exchanges.Clear();
        Changed?.Invoke();
    }

    public void Dispose() => Stop();
}
