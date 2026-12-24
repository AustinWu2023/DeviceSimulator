using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace SimulatorWeb.Assistant;

/// <summary>
/// AI 助理的追蹤與指標，由 ServiceDefaults 依名稱「DeviceSimulator.*」收集。
/// 一次提問是一個追蹤，底下是每次呼叫模型與查詢資料的耗時。不記錄對話內容、查詢參數與使用者。
/// </summary>
internal static class AssistantTracing
{
    public const string SourceName = "DeviceSimulator.Assistant";

    private static readonly ActivitySource Source = new(SourceName);

    /// <summary>記錄每次呼叫模型的耗時、token 數與錯誤（OpenTelemetry 的 GenAI 標準名稱 gen_ai.*）</summary>
    public static IChatClient WithTelemetry(this IChatClient model) => model.AsBuilder()
        // 明確關閉：預設值會受環境變數 OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT 影響
        .UseOpenTelemetry(sourceName: SourceName, configure: c => c.EnableSensitiveData = false)
        .Build();

    /// <summary>開始一次提問，每次都是獨立的追蹤</summary>
    public static Activity? StartQuestion()
    {
        // Blazor 的連線會維持很久，不接在它的追蹤底下
        Activity.Current = null;
        return Source.StartActivity("assistant.question");
    }

    public static Activity? StartQueue() => Source.StartActivity("assistant.queue");

    /// <param name="knownName">工具名稱，模型要求的工具不存在時為 null。模型輸出的名稱不可信，不寫入追蹤</param>
    public static Activity? StartTool(string? knownName) => Source.StartActivity($"execute_tool {knownName ?? "unknown"}");
}
