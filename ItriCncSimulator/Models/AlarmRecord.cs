using System.Globalization;
using System.Text.RegularExpressions;

namespace ItriCncSimulator.Models;

/// <summary>一筆警報紀錄。內容是發生當時的，之後修改 <see cref="AlarmType.All"/> 不影響既有紀錄</summary>
public sealed partial record AlarmRecord(DateTimeOffset RaisedAt, string Code, AlarmLevel Level, string Message)
{
    /// <summary>alarmhistory 多筆之間的分隔符，與下游系統解析的格式一致</summary>
    private const char Separator = ';';

    // 下游系統把警報時間當成台灣當地時間解讀，不受主機時區影響
    private static readonly TimeSpan TaiwanOffset = TimeSpan.FromHours(8);

    /// <summary>
    /// 轉成實際設備的格式，欄位前後的空白與毫秒固定為 .000 都照實際設備，例：
    /// <c>2026-01-01 10:00:00.000| 2003| EX |  SPINDLE OVERHEAT</c>、<c>2026-01-01 10:05:00.000| 3001| PS | 找不到加工程式</c>
    /// </summary>
    public string ToLogEntry() => string.Create(CultureInfo.InvariantCulture,
        // 實際設備 EX 的訊息前面多一個空白
        $"{RaisedAt.ToOffset(TaiwanOffset):yyyy-MM-dd HH:mm:ss}.000| {Code}| {Level.ToString().ToUpperInvariant()} | {(Level == AlarmLevel.Ex ? " " : "")}{Message}");

    /// <summary>組成 alarmhistory，最舊的在最前面</summary>
    public static string ToHistory(IEnumerable<AlarmRecord> records) =>
        string.Join(Separator, records.Select(r => r.ToLogEntry()));

    /// <summary>解析 alarmhistory，略過格式不同的內容（例如更早期模擬器的格式）</summary>
    public static IReadOnlyList<AlarmRecord> ParseHistory(string? history) =>
        [.. (history ?? "").Split(Separator, StringSplitOptions.RemoveEmptyEntries).Select(Parse).OfType<AlarmRecord>()];

    private static AlarmRecord? Parse(string entry)
    {
        var m = EntryPattern().Match(entry);
        if (!m.Success || !Enum.TryParse<AlarmLevel>(m.Groups["level"].Value, ignoreCase: true, out var level)
            || !DateTime.TryParseExact(m.Groups["time"].Value, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time)) return null;
        var message = m.Groups["message"].Value;
        if (level == AlarmLevel.Ex && message.StartsWith(' ')) message = message[1..];
        return new AlarmRecord(new DateTimeOffset(time, TaiwanOffset).ToUniversalTime(), m.Groups["code"].Value, level, message);
    }

    [GeneratedRegex(@"^(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3})\| (?<code>\S+)\| (?<level>[A-Z]+) \| (?<message>.*)$")]
    private static partial Regex EntryPattern();
}
