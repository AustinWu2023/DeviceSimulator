namespace MqttBrokerManagement;

/// <summary>MQTT Topic 路徑的共用規則，所有模組都用同一套</summary>
public static class TopicPath
{
    /// <summary>去掉前後空白與斜線</summary>
    public static string Normalize(string? path) => (path ?? "").Trim().Trim('/');

    /// <summary>用斜線組合各段，每段先正規化，空白的略過</summary>
    public static string Join(params string?[] segments) =>
        string.Join('/', segments.Select(Normalize).Where(s => s.Length > 0));

    /// <summary>是否包含 MQTT 萬用字元（+ #），發送的 Topic 不可使用</summary>
    public static bool ContainsWildcard(string? path) => path is not null && path.IndexOfAny(['+', '#']) >= 0;
}
