using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MqttBrokerManagement;

/// <summary>MQTT 訊息內容的格式，發送與畫面顯示共用，確保看到的就是實際送出的內容</summary>
public static class MqttPayload
{
    // 駝峰、忽略 null；中文直接輸出，不轉成 \uXXXX（內容不會直接嵌入 HTML，可放寬跳脫規則）
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>文字與時間直接輸出、不加雙引號（與實際設備相同，下游會把引號當成內容）；其他型別輸出 JSON</summary>
    public static string Serialize(object payload) => payload switch
    {
        string text => text,
        TimeSpan time => time.ToString("c"),
        _ => JsonSerializer.Serialize(payload, Options)
    };
}
