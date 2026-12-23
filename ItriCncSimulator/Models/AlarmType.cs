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
}
