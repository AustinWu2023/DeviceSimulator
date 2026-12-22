namespace PlcSimulator.Models;

/// <summary>PLC 發送的一則 MQTT 訊息，序列化後欄位為 camelCase</summary>
/// <param name="Ts">取值時間，.NET round-trip（"O"）格式，例：2026-02-06T10:22:38.7170006+00:00</param>
/// <param name="Running">true 為 RUN，false 為 STOP（數值不再變化）</param>
/// <param name="Tags">所有點位目前的值，依設定的順序</param>
public sealed record PlcPayload(string Ts, bool Running, IReadOnlyList<PlcTagValue> Tags);

/// <summary>一個點位目前的值</summary>
/// <param name="Name">點位名稱</param>
/// <param name="Address">位址，沒有設定時為 null（MQTT 訊息中不會出現這個欄位）</param>
/// <param name="Value">依型別為布林、數字或文字</param>
public sealed record PlcTagValue(string Name, string? Address, object Value);
