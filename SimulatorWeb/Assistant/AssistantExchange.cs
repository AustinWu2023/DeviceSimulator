namespace SimulatorWeb.Assistant;

/// <summary>一次問答。回答途中會持續更新</summary>
public sealed class AssistantExchange(string question)
{
    private readonly List<AssistantSource> _sources = [];

    public string Question { get; } = question;
    public string Answer { get; internal set; } = "";

    /// <summary>目前在做什麼，例：正在查詢設備狀態…</summary>
    public string Status { get; internal set; } = "";

    /// <summary>沒有完成的原因，完成時為 null</summary>
    public string? Error { get; internal set; }

    public bool Running { get; internal set; } = true;
    public bool Stopped { get; internal set; }
    /// <summary>有沒有使用過工具。false 時回答沒有任何根據</summary>
    public bool Queried { get; internal set; }

    public IReadOnlyList<AssistantSource> Sources => _sources;

    /// <summary>可以當成之後問題的上文</summary>
    public bool Completed => !Running && !Stopped && Error is null && Answer.Length > 0;

    internal void Add(AssistantSource source) => _sources.Add(source);
}

/// <summary>回答根據的資料，由程式產生，不經過模型</summary>
public sealed record AssistantSource(ToolData Data, DateTimeOffset At);
