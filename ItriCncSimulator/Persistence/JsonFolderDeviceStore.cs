using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using MqttBrokerManagement;
using ItriCncSimulator.Models;
using ItriCncSimulator.Options;

namespace ItriCncSimulator.Persistence;

public interface IDeviceStore
{
    IReadOnlyList<DeviceDefinition> Load();
    void Save(DeviceDefinition device);
    void Delete(Guid id);
}

/// <summary>
/// 每個 MQTT 連線一個資料夾、每台設備一個 JSON 檔：
/// <c>devices/{連線名稱}_{Id 前 8 碼}/{設備名稱}_{Id 前 8 碼}.json</c>，系統預設連線的資料夾固定為 <c>default</c>。
/// 資料夾與檔名只方便人閱讀，載入時以檔案內容（id、brokerId）為準。
/// 不是執行緒安全的，由 DeviceManager 負責加鎖。
/// </summary>
public sealed class JsonFolderDeviceStore : IDeviceStore
{
    private const string DefaultBrokerFolder = "default";
    private const int MaxNameLength = 50; // Linux 檔名上限 255 bytes，中文每字 3 bytes

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 中文直接輸出，方便閱讀
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _root;
    private readonly string _legacyFile;
    private readonly Func<Guid, string> _brokerName;
    private readonly ILogger _logger;
    private readonly Dictionary<Guid, string> _paths = []; // 每台設備目前的檔案位置

    public JsonFolderDeviceStore(IOptions<StorageOptions> options, IHostEnvironment env,
        MqttBrokerManager brokers, ILogger<JsonFolderDeviceStore> logger)
        : this(JsonListFile.Resolve(env, options.Value.DevicesDirectory),
            JsonListFile.Resolve(env, options.Value.DevicesFile), brokers.NameOf, logger)
    {
    }

    public JsonFolderDeviceStore(string root, string legacyFile, Func<Guid, string> brokerName, ILogger logger)
    {
        _root = root;
        _legacyFile = legacyFile;
        _brokerName = brokerName;
        _logger = logger;
    }

    public IReadOnlyList<DeviceDefinition> Load()
    {
        var devices = new Dictionary<Guid, DeviceDefinition>();
        if (Directory.Exists(_root))
        {
            // 新的檔案優先：同一個 id 有多個檔案時（例如手動複製），只採用最近寫入的
            var files = Directory.EnumerateFiles(_root, "*.json", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc);
            foreach (var path in files)
            {
                if (Read(path) is not { } device) continue;
                if (devices.TryAdd(device.Id, device)) _paths[device.Id] = path;
                else _logger.LogWarning("[Store] 設備 id 重複，略過較舊的檔案：{Path}", path);
            }
        }

        MigrateLegacyFile(devices);
        _logger.LogInformation("[Store] 已載入 {Count} 台設備：{Path}", devices.Count, _root);
        return devices.Values.OrderBy(d => d.CreatedAt).ToList();
    }

    public void Save(DeviceDefinition device)
    {
        var path = PathOf(device);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // 改名或換連線：先搬移舊檔再寫入，任何時候中斷都還有一份完整的檔案
        if (_paths.TryGetValue(device.Id, out var old) && old != path && File.Exists(old))
        {
            File.Move(old, path, overwrite: true);
            _paths[device.Id] = path;
            RemoveFolderIfEmpty(old);
        }

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(device, Json));
        File.Move(tmp, path, overwrite: true);
        _paths[device.Id] = path;
    }

    public void Delete(Guid id)
    {
        if (!_paths.TryGetValue(id, out var path)) return;
        if (File.Exists(path)) File.Delete(path);
        _paths.Remove(id);
        RemoveFolderIfEmpty(path);
    }

    private DeviceDefinition? Read(string path)
    {
        try
        {
            var device = JsonSerializer.Deserialize<DeviceDefinition>(File.ReadAllText(path), Json);
            if (device is not null && device.Id != Guid.Empty) return device;
            _logger.LogWarning("[Store] 設備檔沒有 id，略過：{Path}", path);
        }
        catch (JsonException ex)
        {
            // 只影響這一台，其他設備照常載入
            var backup = $"{path}.corrupt-{DateTime.Now:yyyyMMddHHmmss}";
            File.Move(path, backup);
            _logger.LogError(ex, "[Store] 設備檔格式錯誤，已備份為 {Backup}，略過這台設備", backup);
        }
        return null;
    }

    /// <summary>舊版把所有設備存在同一個檔案，第一次啟動時拆成新格式，原檔改名保留</summary>
    private void MigrateLegacyFile(Dictionary<Guid, DeviceDefinition> devices)
    {
        if (!File.Exists(_legacyFile)) return;

        var legacy = new JsonListFile<DeviceDefinition>(_legacyFile, "舊版設備", _logger).Load();
        if (!File.Exists(_legacyFile)) return; // 內容損毀，已由 JsonListFile 備份

        var migrated = legacy.Where(d => devices.TryAdd(d.Id, d)).ToList();
        try
        {
            foreach (var device in migrated) Save(device);
            var backup = $"{_legacyFile}.migrated-{DateTime.Now:yyyyMMddHHmmss}";
            File.Move(_legacyFile, backup);
            _logger.LogInformation("[Store] 已將 {Count} 台設備轉成獨立檔案，原檔保留為 {Backup}", migrated.Count, backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 設備已在記憶體中，原檔也還在，下次啟動會再試一次
            _logger.LogError(ex, "[Store] 舊版設備檔轉換失敗：{Path}", _legacyFile);
        }
    }

    private string PathOf(DeviceDefinition device)
    {
        var folder = device.BrokerId is { } id && id != Guid.Empty
            ? FileName(_brokerName(id), id)
            : DefaultBrokerFolder;
        return Path.Combine(_root, folder, FileName(device.Name, device.Id) + ".json");
    }

    /// <summary>名稱中不能當檔名的字元換成 _，並加上 Id 前 8 碼避免重複</summary>
    private static string FileName(string name, Guid id)
    {
        var sb = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
        {
            if (sb.Length >= MaxNameLength) break;
            var invalid = Rune.IsControl(rune) || (rune.IsAscii && "\\/:*?\"<>|".Contains((char)rune.Value));
            sb.Append(invalid ? "_" : rune.ToString());
        }
        return $"{sb}_{id.ToString("N")[..8]}";
    }

    private void RemoveFolderIfEmpty(string filePath)
    {
        var folder = Path.GetDirectoryName(filePath)!;
        if (folder != _root && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            Directory.Delete(folder);
    }
}
