using System.Globalization;
using System.Text.RegularExpressions;
using PlcSimulator.Models;

namespace PlcSimulator.Simulation;

/// <summary>點位的規則：設定驗證、起始值與每次的變化。數值一律用 decimal 計算，避免 0.1 累加出現誤差</summary>
public static partial class PlcTagRules
{
    public const int MaxNameLength = 100;
    public const int MaxAddressLength = 50;
    public const int MaxTextLength = 200;
    public const decimal MaxReal = 1_000_000_000_000m;
    private const int RandomDecimals = 2;

    // PMC 位址：代號 + 位元組編號，可加上位元 0～7，例：F0.7、R100.0、D100
    [GeneratedRegex(@"^[XYFGREATKCDMN][0-9]{1,5}(?<bit>\.[0-7])?$")]
    private static partial Regex PmcAddress();

    // S7 位址，開頭的 % 可省略：I / Q / M 或 DBn.DB，加上寬度（X 位元、B 位元組、W 字、D 雙字）與位元組編號，位元再加上 0～7
    [GeneratedRegex(@"^%?(?:[IQM]|DB[1-9][0-9]{0,4}\.DBX)[0-9]{1,5}(?<bit>\.[0-7])$|^%?(?:[IQM]|DB[1-9][0-9]{0,4}\.DB)(?<size>[BWD])[0-9]{1,5}$")]
    private static partial Regex S7Address();

    // MELSEC 裝置：X、Y、B、W、SB、SW 為十六進位（FX 的 X、Y 為八進位，同樣符合），其他為十進位；字裝置可加上位元 0～F
    [GeneratedRegex(@"^(?:(?<bit>(?:X|Y|B|SB)[0-9A-F]{1,5}|(?:M|L|F|V|S|SM)[0-9]{1,8})|(?:(?:D|R|ZR|SD)[0-9]{1,8}|S?W[0-9A-F]{1,5})(?<bit>\.[0-9A-F])?)$")]
    private static partial Regex MelsecDevice();

    // SYSMAC 位址，開頭的 % 可省略：CIO（可省略）、W、H、A、D、E（可指定區塊，例：E0_100）加上字編號，可加上位元 00～15
    [GeneratedRegex(@"^%?(?:CIO ?|[WHAD]|E(?:[0-9A-F]{1,2}_)?)?[0-9]{1,5}(?<bit>\.(?:0?[0-9]|1[0-5]))?$")]
    private static partial Regex SysmacAddress();

    /// <summary>此類別是否檢查位址格式</summary>
    public static bool ChecksAddress(PlcCategory category) =>
        category is PlcCategory.Fanuc or PlcCategory.S7 or PlcCategory.Melsec or PlcCategory.Sysmac;

    /// <summary>此型別可以使用的變化方式，不含連動（連動的型別由 CNC 資料決定）</summary>
    public static IReadOnlyList<PlcTagMode> ModesOf(PlcDataType type) => type switch
    {
        PlcDataType.Bool => [PlcTagMode.Fixed, PlcTagMode.Toggle, PlcTagMode.Random],
        PlcDataType.String => [PlcTagMode.Fixed],
        _ => [PlcTagMode.Fixed, PlcTagMode.Increment, PlcTagMode.Random]
    };

    /// <summary>是否使用上下限</summary>
    public static bool UsesRange(this PlcTag tag) =>
        IsNumeric(tag.DataType) && (tag.Mode is PlcTagMode.Increment or PlcTagMode.Random);

    /// <summary>名稱與位址去除前後空白；連動點位的型別改為 CNC 資料的型別，其他點位清除 Signal</summary>
    public static PlcTag Normalized(this PlcTag tag) => tag with
    {
        DataType = tag is { Mode: PlcTagMode.Linked, Signal: { } s } && Enum.IsDefined(s) ? CncMachine.TypeOf(s) : tag.DataType,
        Signal = tag.Mode == PlcTagMode.Linked ? tag.Signal : null,
        Name = (tag.Name ?? "").Trim(),
        Address = (tag.Address ?? "").Trim(),
        InitialValue = tag.DataType == PlcDataType.String ? tag.InitialValue ?? "" : (tag.InitialValue ?? "").Trim()
    };

    /// <summary>檢查正規化後的設定，合法時回傳 null</summary>
    public static string? GetValidationError(PlcTag tag, PlcCategory category = PlcCategory.Generic)
    {
        if (tag.Name.Length == 0) return "請輸入點位名稱";
        if (tag.Name.Length > MaxNameLength) return $"點位名稱不可超過 {MaxNameLength} 個字";
        var label = $"點位「{tag.Name}」";
        if (tag.Address.Length > MaxAddressLength) return $"{label}的位址不可超過 {MaxAddressLength} 個字";
        if (!Enum.IsDefined(tag.DataType)) return $"{label}的型別不正確";
        if (tag.Address.Length > 0 && GetAddressError(tag, category) is { } addressError) return label + addressError;
        if (tag.Mode == PlcTagMode.Linked)
        {
            if (CncProfile.Of(category) is null) return $"{label}不能使用連動，只有 {CncProfile.SupportedNames} 可以使用";
            return tag.Signal is { } signal && Enum.IsDefined(signal) ? null : $"{label}請選擇要連動的 CNC 資料";
        }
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

    /// <summary>檢查有固定格式的位址，合法或不需要檢查時回傳 null</summary>
    private static string? GetAddressError(PlcTag tag, PlcCategory category)
    {
        var isBool = tag.DataType == PlcDataType.Bool;
        switch (category)
        {
            case PlcCategory.Fanuc:
                if (PmcAddress().Match(tag.Address) is not { Success: true } pmc)
                    return $"的位址「{tag.Address}」不是 PMC 位址，例：F0.7、R100.0、D100";
                if (pmc.Groups["bit"].Success == isBool) return null;
                return isBool ? $"是 Bool，位址要指定位元 0～7，例：{tag.Address}.0" : "不是 Bool，位址不可指定位元";

            case PlcCategory.S7:
                if (S7Address().Match(tag.Address) is not { Success: true } s7)
                    return $"的位址「{tag.Address}」不是 S7 位址，例：M0.0、MW20、DB1.DBX0.0、DB1.DBW2";
                var size = s7.Groups["bit"].Success ? "X" : s7.Groups["size"].Value;
                var (expected, example) = tag.DataType switch
                {
                    PlcDataType.Bool => ("X", "M0.0、DB1.DBX0.0"),
                    PlcDataType.Int16 => ("W", "MW20、DB1.DBW2"),
                    PlcDataType.String => ("B", "DB1.DBB10"),
                    _ => ("D", "MD20、DB1.DBD4")
                };
                return size == expected ? null : $"的型別 {tag.DataType} 與位址「{tag.Address}」的寬度不符，例：{example}";

            case PlcCategory.Melsec:
                if (MelsecDevice().Match(tag.Address) is not { Success: true } melsec)
                    return $"的位址「{tag.Address}」不是 MELSEC 裝置，例：M0、X1A、D100、D100.F";
                if (melsec.Groups["bit"].Success == isBool) return null;
                return isBool ? "是 Bool，請使用位元裝置或指定位元 0～F，例：M0、D100.0" : "不是 Bool，請使用字裝置，例：D100、W1A";

            case PlcCategory.Sysmac:
                if (SysmacAddress().Match(tag.Address) is not { Success: true } sysmac)
                    return $"的位址「{tag.Address}」不是 SYSMAC 位址，例：0.00、W0.00、D100、E0_100";
                if (sysmac.Groups["bit"].Success == isBool) return null;
                return isBool ? $"是 Bool，位址要指定位元 00～15，例：{tag.Address}.00" : "不是 Bool，位址不可指定位元";

            default:
                return null;
        }
    }

    /// <summary>新增點位時的值，不適用於連動點位（由 <see cref="CncMachine.ValueOf"/> 取得）</summary>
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
