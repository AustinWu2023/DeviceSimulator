namespace PlcSimulator.Models;

/// <summary>點位的資料型別</summary>
public enum PlcDataType
{
    /// <summary>布林（true / false）</summary>
    Bool,

    /// <summary>16 位元有號整數（-32768～32767）</summary>
    Int16,

    /// <summary>32 位元有號整數</summary>
    Int32,

    /// <summary>小數</summary>
    Real,

    /// <summary>文字</summary>
    String
}

/// <summary>點位數值的變化方式，每個發送間隔變化一次</summary>
public enum PlcTagMode
{
    /// <summary>固定值</summary>
    Fixed,

    /// <summary>每次加上遞增量，超出範圍時從另一端重新開始（遞增量為負數時遞減）</summary>
    Increment,

    /// <summary>每次在範圍內隨機取值</summary>
    Random,

    /// <summary>每次在 true / false 之間切換，只能用於 Bool</summary>
    Toggle,

    /// <summary>連動 CNC 的資料（<see cref="CncSignal"/>），不能用於通用類別</summary>
    Linked
}

/// <summary>
/// 一個點位的設定，規則在 <see cref="PlcSimulator.Simulation.PlcTagRules"/>。
/// 也直接用於存檔，新增欄位時要給預設值，讓舊的存檔仍能讀取。
/// </summary>
/// <param name="Name">名稱，同一台 PLC 內不可重複</param>
/// <param name="Address">位址，可留空。只是標示，不影響行為（例：D100、DB1.DBW0）；FANUC、S7、MELSEC、SYSMAC 會檢查各自的位址格式</param>
/// <param name="InitialValue">固定值或起始值，Random 與 Linked 不使用。Bool 為 true / false</param>
/// <param name="Min">下限，用於數值型別的 Increment 與 Random</param>
/// <param name="Max">上限，用於數值型別的 Increment 與 Random</param>
/// <param name="Step">遞增量，用於 Increment</param>
/// <param name="Signal">連動的 CNC 資料，只用於 Linked，型別由它決定</param>
public sealed record PlcTag(
    string Name,
    string Address = "",
    PlcDataType DataType = PlcDataType.Int16,
    PlcTagMode Mode = PlcTagMode.Fixed,
    string InitialValue = "0",
    decimal Min = 0,
    decimal Max = 100,
    decimal Step = 1,
    CncSignal? Signal = null);
