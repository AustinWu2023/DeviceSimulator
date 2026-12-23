using System.Text.RegularExpressions;

namespace SimulatorWeb.Assistant;

public sealed record AnswerSpan(string Text, bool Bold);

/// <param name="ListTag">ul、ol，一般段落為 null</param>
public sealed record AnswerBlock(string? ListTag, IReadOnlyList<IReadOnlyList<AnswerSpan>> Lines);

/// <summary>
/// 把回答分成段落、清單與粗體。只支援這些格式，由畫面以純文字輸出；
/// HTML、連結與圖片都顯示成原本的文字，回答無法讓瀏覽器連到外部。
/// </summary>
public static partial class AnswerFormat
{
    public static IReadOnlyList<AnswerBlock> Parse(string answer)
    {
        var blocks = new List<(string? Tag, List<IReadOnlyList<AnswerSpan>> Lines)>();
        var newBlock = true;
        foreach (var line in answer.Split('\n').Select(l => l.Trim()))
        {
            if (line.Length == 0)
            {
                newBlock = true;
                continue;
            }
            var (tag, text) = Bullet().Match(line) is { Success: true } b ? ("ul", line[b.Length..])
                : Number().Match(line) is { Success: true } n ? ("ol", line[n.Length..])
                : ((string?)null, Heading().Replace(line, ""));
            // 清單項目之間的空行不分段，否則編號會重新開始
            if (blocks.Count == 0 || blocks[^1].Tag != tag || (newBlock && tag is null)) blocks.Add((tag, []));
            blocks[^1].Lines.Add(Spans(text));
            newBlock = false;
        }
        return [.. blocks.Select(b => new AnswerBlock(b.Tag, b.Lines))];
    }

    private static List<AnswerSpan> Spans(string text)
    {
        var parts = text.Split("**");
        // 成對的 ** 之間才是粗體；還沒收到結尾時先當成粗體，避免逐字顯示時跳動
        return [.. parts.Select((part, i) => new AnswerSpan(part, i % 2 == 1)).Where(s => s.Text.Length > 0)];
    }

    [GeneratedRegex(@"^[-*•]\s+")] private static partial Regex Bullet();
    [GeneratedRegex(@"^\d{1,3}[.、)]\s+")] private static partial Regex Number();
    [GeneratedRegex(@"^#{1,6}\s+")] private static partial Regex Heading();
}
