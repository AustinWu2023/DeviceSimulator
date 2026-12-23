using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace SimulatorWeb.Assistant;

/// <summary>
/// 工具查到的資料。交給模型與顯示在「資料來源」的是同一份，使用者可以核對模型有沒有說錯。
/// </summary>
/// <param name="Title">例：設備狀態</param>
/// <param name="Scope">查詢的範圍，例：12/22 開始的生產</param>
/// <param name="Rows">每列的欄位數與 Columns 相同</param>
/// <param name="Total">符合條件的總數，可能多於 Rows</param>
/// <param name="Summary">由程式算好的台數或合計</param>
public sealed record ToolData(string Title, string Scope, IReadOnlyList<string> Columns, IReadOnlyList<string[]> Rows, int Total, string Summary = "")
{
    // 中文不轉成 \uXXXX，模型比較容易讀，也比較短
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public string ToModelText() => JsonSerializer.Serialize(new
    {
        範圍 = Clean(Scope),
        總筆數 = Total,
        列出筆數 = Rows.Count,
        摘要 = PromptGuard.Clean(Summary, 1000),
        資料 = Rows.Select(row => Columns.Zip(row).ToDictionary(c => c.First, c => Clean(c.Second)))
    }, Json);

    private static string Clean(string text) => PromptGuard.Clean(text, PromptGuard.MaxFieldLength);
}

/// <summary>參數不正確或找不到，訊息會交給模型</summary>
public sealed class ToolInputException(string message) : Exception(message);
