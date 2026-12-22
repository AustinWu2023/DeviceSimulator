namespace PlcSimulator.Models;

/// <summary>CNC 的警報，各廠牌可用的警報在 <see cref="PlcSimulator.Simulation.CncProfile"/></summary>
/// <param name="Code">代號，與 CNC 畫面相同，例：SP9001（FANUC）、41（Mazak）</param>
/// <param name="Number">警報號碼</param>
/// <param name="Type">警報類別</param>
/// <param name="Message">官方警報表的訊息原文</param>
public sealed record CncAlarm(string Code, int Number, string Type, string Message)
{
    /// <summary>例：SP9001 SSPA:01 MOTOR OVERHEAT</summary>
    public override string ToString() => $"{Code} {Message}";
}
