using System.Globalization;
using PlcSimulator.Models;

namespace PlcSimulator.Simulation;

/// <summary>點位的規則：設定驗證、起始值與每次的變化。數值一律用 decimal 計算，避免 0.1 累加出現誤差</summary>
public static class PlcTagRules
{
    public const int MaxNameLength = 100;
    public const int MaxAddressLength = 50;
    public const int MaxTextLength = 200;
    public const decimal MaxReal = 1_000_000_000_000m;
    private const int RandomDecimals = 2;

    /// <summary>此型別可以使用的變化方式</summary>
    public static IReadOnlyList<PlcTagMode> ModesOf(PlcDataType type) => type switch
    {
        PlcDataType.Bool => [PlcTagMode.Fixed, PlcTagMode.Toggle, PlcTagMode.Random],
        PlcDataType.String => [PlcTagMode.Fixed],
        _ => [PlcTagMode.Fixed, PlcTagMode.Increment, PlcTagMode.Random]
    };

    /// <summary>是否使用上下限</summary>
    public static bool UsesRange(this PlcTag tag) =>
        IsNumeric(tag.DataType) && (tag.Mode is PlcTagMode.Increment or PlcTagMode.Random);

    public static PlcTag Normalized(this PlcTag tag) => tag with
    {
        Name = (tag.Name ?? "").Trim(),
        Address = (tag.Address ?? "").Trim(),
        InitialValue = tag.DataType == PlcDataType.String ? tag.InitialValue ?? "" : (tag.InitialValue ?? "").Trim()
    };

    /// <summary>檢查正規化後的設定，合法時回傳 null</summary>
    public static string? GetValidationError(PlcTag tag)
    {
        if (tag.Name.Length == 0) return "請輸入點位名稱";
        if (tag.Name.Length > MaxNameLength) return $"點位名稱不可超過 {MaxNameLength} 個字";
        var label = $"點位「{tag.Name}」";
        if (tag.Address.Length > MaxAddressLength) return $"{label}的位址不可超過 {MaxAddressLength} 個字";
        if (!Enum.IsDefined(tag.DataType)) return $"{label}的型別不正確";
        if (!ModesOf(tag.DataType).Contains(tag.Mode)) return $"{label}的型別 {tag.DataType} 不能使用此變化方式";

        if (tag.UsesRange())
        {
            if (!IsInType(tag.DataType, tag.Min) || !IsInType(tag.DataType, tag.Max))
                return $"{label}的上下限不符合型別 {tag.DataType}";
            if (tag.Min >= tag.Max) return $"{label}的下限需小於上限";
        }
        if (tag.Mode == PlcTagMode.Increment && (tag.Step == 0 || !IsInType(tag.DataType, tag.Step)))
            return $"{label}的遞增量不可為 0，且需符合型別 {tag.DataType}";
        if (tag.Mode == PlcTagMode.Random) return null; // 不使用起始值

        if (Parse(tag.DataType, tag.InitialValue) is not { } value) return $"{label}的值不符合型別 {tag.DataType}";
        if (tag.Mode == PlcTagMode.Increment && !IsInRange(tag, value)) return $"{label}的起始值需在上下限之間";
        return null;
    }

    /// <summary>新增點位時的值</summary>
    public static object Initial(PlcTag tag) =>
        tag.Mode == PlcTagMode.Random ? Draw(tag) : Parse(tag.DataType, tag.InitialValue)!;

    /// <summary>下一個值</summary>
    public static object Next(PlcTag tag, object current) => tag.Mode switch
    {
        PlcTagMode.Increment => Increase(tag, (decimal)current),
        PlcTagMode.Random => Draw(tag),
        PlcTagMode.Toggle => !(bool)current,
        _ => current
    };

    /// <summary>把存檔的文字還原成目前值，不符合目前的設定時回傳 null</summary>
    public static object? RestoreValue(PlcTag tag, string? text) =>
        text is not null && Parse(tag.DataType, text) is { } value && (!tag.UsesRange() || IsInRange(tag, value)) ? value : null;

    public static string Format(object value) => value switch
    {
        bool b => b ? "true" : "false",
        decimal d => d.ToString(CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    private static object? Parse(PlcDataType type, string text)
    {
        switch (type)
        {
            case PlcDataType.String:
                return text.Length <= MaxTextLength ? text : null;
            case PlcDataType.Bool:
                return text switch { "1" => true, "0" => false, _ => bool.TryParse(text, out var b) ? b : null };
            default:
                return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && IsInType(type, d)
                    ? d : null;
        }
    }

    private static bool IsNumeric(PlcDataType type) => type is PlcDataType.Int16 or PlcDataType.Int32 or PlcDataType.Real;

    private static bool IsInType(PlcDataType type, decimal value) => type switch
    {
        PlcDataType.Int16 => value is >= short.MinValue and <= short.MaxValue && decimal.IsInteger(value),
        PlcDataType.Int32 => value is >= int.MinValue and <= int.MaxValue && decimal.IsInteger(value),
        _ => value is >= -MaxReal and <= MaxReal
    };

    private static bool IsInRange(PlcTag tag, object value) => value is decimal d && d >= tag.Min && d <= tag.Max;

    private static decimal Increase(PlcTag tag, decimal current)
    {
        var next = current + tag.Step;
        return next > tag.Max ? tag.Min : next < tag.Min ? tag.Max : next;
    }

    private static object Draw(PlcTag tag)
    {
        if (tag.DataType == PlcDataType.Bool) return Random.Shared.Next(2) == 1;
        if (tag.DataType != PlcDataType.Real) return (decimal)Random.Shared.NextInt64((long)tag.Min, (long)tag.Max + 1);
        // 四捨五入可能超出上下限（例：上限 0.004），需再限制一次
        var value = tag.Min + (tag.Max - tag.Min) * (decimal)Random.Shared.NextDouble();
        return Math.Clamp(Math.Round(value, RandomDecimals), tag.Min, tag.Max);
    }
}
