namespace ItriCncSimulator.Models;

/// <summary>警報等級，與實際 ITRI 設備（FANUC 控制器）送出的代號一致</summary>
public enum AlarmLevel
{
    /// <summary>EX：外部警報（機台廠設定的警報，例如急停、門連鎖）</summary>
    Ex,

    /// <summary>PS：程式警報（加工程式或操作錯誤）</summary>
    Ps,

    /// <summary>OT：超程警報（軸移動超出行程）</summary>
    Ot
}

/// <summary>可以觸發的警報種類，警報碼與訊息為自訂的範例</summary>
/// <param name="Code">警報碼，例：2001</param>
public sealed record AlarmType(string Code, AlarmLevel Level, string Message)
{
    // 下游系統把警報時間當成台灣當地時間解讀，不受主機時區影響
    private static readonly TimeSpan TaiwanOffset = TimeSpan.FromHours(8);

    public static IReadOnlyList<AlarmType> All { get; } =
    [
        new("2001", AlarmLevel.Ex, "DOOR OPEN"),
        new("2002", AlarmLevel.Ex, "COOLANT LEVEL LOW"),
        new("2003", AlarmLevel.Ex, "SPINDLE OVERHEAT"),
        new("2004", AlarmLevel.Ex, "LUBRICATION PRESSURE LOW"),
        new("3001", AlarmLevel.Ps, "找不到加工程式"),
        new("3002", AlarmLevel.Ps, "刀具編號不存在"),
        new("4001", AlarmLevel.Ot, "X 軸超出正向行程"),
        new("4002", AlarmLevel.Ot, "X 軸超出負向行程")
    ];

    public static AlarmType? Find(string? code) => All.FirstOrDefault(a => a.Code == code?.Trim());

    /// <summary>等級代號，例：EX</summary>
    public string LevelCode => Level.ToString().ToUpperInvariant();

    /// <summary>
    /// 轉成實際設備的格式，欄位前後的空白與毫秒固定為 .000 都照實際設備，例：
    /// <c>2026-01-01 10:00:00.000| 2003| EX |  SPINDLE OVERHEAT</c>、<c>2026-01-01 10:05:00.000| 3001| PS | 找不到加工程式</c>
    /// </summary>
    public string ToAlarmLogEntry(DateTimeOffset raisedAt) => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        // 實際設備 EX 的訊息前面多一個空白
        $"{raisedAt.ToOffset(TaiwanOffset):yyyy-MM-dd HH:mm:ss}.000| {Code}| {LevelCode} | {(Level == AlarmLevel.Ex ? " " : "")}{Message}");
}
