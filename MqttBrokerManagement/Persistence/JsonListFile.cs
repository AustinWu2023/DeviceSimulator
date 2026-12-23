using System.Text.Json;
using System.Text.Json.Serialization;

namespace MqttBrokerManagement;

public static class JsonListFile
{
    /// <summary>相對路徑以 ContentRoot 為基準（容器內為 /app）</summary>
    public static string Resolve(IHostEnvironment env, string path) =>
        Path.GetFullPath(Path.Combine(env.ContentRootPath, path));
}

/// <summary>
/// 以 JSON 檔保存一個清單。寫入時先寫暫存檔再取代，避免寫到一半造成檔案損毀。
/// </summary>
public sealed class JsonListFile<T>(string path, string label, ILogger logger)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public IReadOnlyList<T> Load()
    {
        if (!File.Exists(path))
        {
            logger.LogInformation("[Store] {Label}設定檔不存在，從空白開始：{Path}", label, path);
            return [];
        }

        try
        {
            var items = JsonSerializer.Deserialize<List<T>>(File.ReadAllText(path), Json) ?? [];
            logger.LogInformation("[Store] 已載入 {Count} 筆{Label}：{Path}", items.Count, label, path);
            return items;
        }
        catch (JsonException ex)
        {
            // 檔案損毀時先備份，避免下次存檔把原始內容蓋掉
            var backup = $"{path}.corrupt-{DateTime.Now:yyyyMMddHHmmss}";
            File.Move(path, backup);
            logger.LogError(ex, "[Store] {Label}設定檔格式錯誤，已備份為 {Backup}，從空白開始", label, backup);
            return [];
        }
    }

    /// <summary>複製一份目前的檔案，用在有部分內容無法載入時，避免下次存檔後遺失。回傳備份的路徑</summary>
    public string Backup()
    {
        var backup = $"{path}.invalid-{DateTime.Now:yyyyMMddHHmmss}";
        File.Copy(path, backup, overwrite: true);
        return backup;
    }

    public void Save(IEnumerable<T> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(items, Json));
        File.Move(tmp, path, overwrite: true);
    }
}
