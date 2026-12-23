using System.Data.Common;
using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using DeviceSimulator.Persistence.Accounts;
using DeviceSimulator.Telemetry;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.AI;
using SimulatorWeb.Accounts;

namespace SimulatorWeb.Assistant;

/// <param name="Label">畫面與提示詞中的名稱</param>
/// <param name="Policy">需要的權限，與頁面、API 使用同一組 <see cref="Policies"/></param>
/// <param name="Example">剛開啟時顯示的範例問題</param>
public sealed record AssistantTool(AIFunction Function, string Label, string Policy, string? Example = null);

/// <param name="Text">交給模型的內容</param>
/// <param name="Data">沒有查到資料時為 null</param>
public sealed record ToolResult(string Text, ToolData? Data = null);

/// <summary>
/// 模型能使用的工具與權限檢查。這裡假設模型可能被騙：不論它要求什麼，都只能執行清單內的查詢，
/// 而且每次執行前重新檢查登入者的權限。新增工具時必須指定權限，而且只能查詢。
/// </summary>
public sealed class AssistantTools
{
    private readonly IReadOnlyList<AssistantTool> _tools;
    private readonly IAuthorizationService _authorization;
    private readonly UserManager _users;
    private readonly ILogger<AssistantTools> _logger;

    public AssistantTools(StatusQueries status, HistoryQueries history, ITelemetryQuery telemetry,
        IAuthorizationService authorization, UserManager users, ILogger<AssistantTools> logger)
    {
        (_authorization, _users, _logger) = (authorization, users, logger);
        _tools =
        [
            Tool("list_devices", "設備狀態", Policies.ManageDevices, status.ListDevices, "目前有哪些設備有警報？"),
            Tool("get_device", "設備詳細資料", Policies.ManageDevices, status.GetDevice),
            Tool("list_mqtt_connections", "MQTT 連線", Policies.ManageDevices, status.ListMqttConnections, "MQTT 有斷線嗎？"),
            Tool("list_production_runs", "生產紀錄", Policies.ViewHistory, history.ListProductionRunsAsync),
            Tool("summarize_production", "產量統計", Policies.ViewHistory, history.SummarizeProductionAsync, "昨天產量最多的是哪一台？"),
            .. telemetry.Enabled
                ? [Tool("summarize_metric", "數據統計", Policies.ViewHistory, history.SummarizeMetricAsync, "電流環今天的平均電流是多少？")]
                : Array.Empty<AssistantTool>()
        ];
    }

    public IReadOnlyList<AssistantTool> All => _tools;

    /// <summary>登入者能使用的工具</summary>
    public async Task<IReadOnlyList<AssistantTool>> AllowedAsync(ClaimsPrincipal user)
    {
        var allowed = new List<AssistantTool>();
        foreach (var tool in _tools)
            if (await IsAllowedAsync(user, tool)) allowed.Add(tool);
        return allowed;
    }

    /// <summary>執行模型要求的工具。失敗時不拋出例外，把原因交給模型</summary>
    public async Task<ToolResult> ExecuteAsync(ClaimsPrincipal user, FunctionCallContent call, CancellationToken ct)
    {
        var name = _users.FindUser(user)?.Username ?? "（登入已失效）";
        var tool = _tools.FirstOrDefault(t => t.Function.Name == call.Name);
        if (tool is null)
        {
            _logger.LogWarning("[AI] {Username} 的對話要求不存在的工具", name);
            return new("沒有這個工具");
        }
        if (!await IsAllowedAsync(user, tool))
        {
            _logger.LogWarning("[AI] {Username} 沒有權限使用 {Tool}", name, tool.Function.Name);
            return new($"這個帳號沒有權限查詢{tool.Label}");
        }

        var elapsed = Stopwatch.StartNew();
        try
        {
            var data = (ToolData)(await tool.Function.InvokeAsync(new AIFunctionArguments(call.Arguments), ct))!;
            _logger.LogInformation("[AI] {Username} 使用 {Tool}，{Count} 筆，{Elapsed} ms", name, tool.Function.Name, data.Total, elapsed.ElapsedMilliseconds);
            return new(data.ToModelText(), data);
        }
        catch (ToolInputException ex)
        {
            return new(PromptGuard.Clean(ex.Message, 1000));
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or NotSupportedException)
        {
            return new("參數不正確，請依工具的說明重新呼叫");
        }
        catch (Exception ex) when (ex is TelemetryUnavailableException or DbException or InvalidOperationException or TimeoutException)
        {
            _logger.LogError(ex, "[AI] {Tool} 查詢失敗", tool.Function.Name);
            return new($"目前無法查詢{tool.Label}，請使用者稍後再試");
        }
    }

    /// <summary>登入仍有效，而且角色有權限。停用帳號或改角色後立即不通過</summary>
    private async Task<bool> IsAllowedAsync(ClaimsPrincipal user, AssistantTool tool) =>
        _users.FindUser(user) is not null && (await _authorization.AuthorizeAsync(user, tool.Policy)).Succeeded;

    private static AssistantTool Tool(string name, string label, string policy, Delegate query, string? example = null) => new(
        AIFunctionFactory.Create(query, new AIFunctionFactoryOptions
        {
            Name = name,
            MarshalResult = (result, _, _) => ValueTask.FromResult(result) // 保留 ToolData，不先轉成 JSON
        }), label, policy, example);
}
