namespace MqttBrokerManagement;

/// <summary>發送間隔的共用規則，所有模組都用同一套</summary>
public static class PublishInterval
{
    public const int MinMs = 1000;
    public const int MaxMs = 3_600_000;

    /// <summary>秒轉毫秒，可以有小數（例：1.5 秒）。只避免溢位，是否在允許範圍由 <see cref="GetValidationError"/> 檢查</summary>
    public static int FromSeconds(double seconds) =>
        (int)Math.Round(Math.Clamp(seconds * 1000, int.MinValue, int.MaxValue));

    /// <summary>毫秒轉秒，保留小數</summary>
    public static double ToSeconds(int intervalMs) => intervalMs / 1000.0;

    /// <summary>不在允許範圍時回傳錯誤訊息，合法時回傳 null</summary>
    public static string? GetValidationError(int intervalMs) =>
        intervalMs is < MinMs or > MaxMs ? $"發送間隔需介於 {MinMs / 1000} 到 {MaxMs / 1000} 秒" : null;
}
