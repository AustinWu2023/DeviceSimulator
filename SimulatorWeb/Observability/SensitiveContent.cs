using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SimulatorWeb.Observability;

/// <summary>寫進追蹤前的處理：遮蔽密碼，並限制長度</summary>
internal static class SensitiveContent
{
    public const int MaxLength = 4096;
    public const string Mask = "***";
    public const string Unreadable = "（不是有效的 JSON，不記錄）";

    private static readonly string[] SecretNames = ["password", "secret", "token"];
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static bool IsSecret(string name) => SecretNames.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase));

    /// <summary>無法解析時不記錄原文，因為無法確認裡面有沒有密碼。先遮蔽再截斷</summary>
    public static string FromJson(ReadOnlySpan<byte> json)
    {
        try
        {
            var node = JsonNode.Parse(json);
            MaskSecrets(node);
            return Truncate(node?.ToJsonString(Readable) ?? "null");
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) // ArgumentException：重複的欄位名稱
        {
            return Unreadable;
        }
    }

    public static string FromQuery(IQueryCollection query) =>
        Truncate(string.Join("&", query.Select(q => $"{q.Key}={(IsSecret(q.Key) ? Mask : q.Value.ToString())}")));

    public static string Truncate(string text) =>
        text.Length <= MaxLength ? text : $"{text[..MaxLength]}…（共 {text.Length} 字，只保留前 {MaxLength} 字）";

    private static void MaskSecrets(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            foreach (var item in array) MaskSecrets(item);
        }
        else if (node is JsonObject obj)
        {
            foreach (var (name, value) in obj.ToList())
            {
                // hasPassword 這類是非值不是密碼，保留
                if (IsSecret(name) && value is not null && value.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) obj[name] = Mask;
                else MaskSecrets(value);
            }
        }
    }
}
