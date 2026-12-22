namespace EnergyMeterSimulator.Models;

/// <summary>
/// 電流環（Finder 電表）發送的一則 MQTT 訊息，序列化後欄位為 camelCase。
/// 欄位與單位：電流是 mA，功率是 W，累計用電量是 kWh。
/// </summary>
/// <param name="Ts">量測時間，.NET round-trip（"O"）格式，例：2026-02-06T10:22:38.7170006+00:00</param>
/// <param name="Voltage">電壓（V）</param>
/// <param name="Current">電流（mA），有效值，反接時仍為正值</param>
/// <param name="PowerConsumption">有效功率（W），反接時為負值</param>
/// <param name="PowerFactor">功率因數，反接時為負值</param>
/// <param name="TotalEnergy">累計用電量（kWh），不會歸零；反接時會遞減</param>
/// <param name="Frequence">頻率（Hz），欄位名稱刻意維持此拼法</param>
public sealed record FinderPayload(
    string Ts,
    double Voltage,
    double Current,
    double PowerConsumption,
    double PowerFactor,
    double TotalEnergy,
    double Frequence);
