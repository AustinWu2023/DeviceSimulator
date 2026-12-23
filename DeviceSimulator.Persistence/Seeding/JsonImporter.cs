using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceSimulator.Persistence.Entities;
using EnergyMeterSimulator.Models;
using EnergyMeterSimulator.Simulation;
using ItriCncSimulator.Models;
using ItriCncSimulator.Simulation;
using Microsoft.Extensions.Options;
using MqttBrokerManagement;
using PlcSimulator.Models;
using PlcSimulator.Simulation;

namespace DeviceSimulator.Persistence.Seeding;

/// <summary>
/// 把改用資料庫之前的 JSON 存檔轉成資料表內容。內容不正確的項目會略過並記錄錯誤，原始檔案一律保留。
/// </summary>
internal sealed class JsonImporter(
    IOptions<StorageOptions> options, IHostEnvironment env, PasswordProtector protector, ILogger<JsonImporter> logger)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private string BrokersFile => Resolve(options.Value.BrokersFile);
    private string DevicesDirectory => Resolve(options.Value.DevicesDirectory);
    private string DevicesFile => Resolve(options.Value.DevicesFile);
    private string MetersFile => Resolve(options.Value.CurrentLoopsFile);
    private string PlcsFile => Resolve(options.Value.PlcsFile);

    public bool HasFiles => DeviceFiles().Any()
        || File.Exists(BrokersFile) || File.Exists(DevicesFile) || File.Exists(MetersFile) || File.Exists(PlcsFile);

    public IReadOnlyList<BaseEntity> Read()
    {
        var entities = new List<BaseEntity>();
        var ids = new HashSet<Guid>();
        var brokerIds = new HashSet<Guid> { Guid.Empty };
        var brokerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var d in ReadList<BrokerDefinition>(BrokersFile, "MQTT 連線"))
        {
            var error = Broker.GetValidationError(new BrokerInput(d.Name, d.Host, d.Port, d.Username, d.Password, d.UseTls, d.DefaultTopicPrefix))
                ?? (brokerNames.Contains(d.Name) ? "名稱重複" : null);
            if (!Accept("MQTT 連線", d.Id, d.Name, error)) continue;
            brokerNames.Add(d.Name);
            brokerIds.Add(d.Id);
            entities.Add(MqttBrokerEntity.Create(d, protector));
        }

        var topics = new HashSet<(Guid, string)>();
        foreach (var d in ReadDevices())
        {
            var settings = new DeviceSettings(d.Name, d.TopicPrefix, d.BrokerId ?? Guid.Empty, d.IntervalMs);
            if (AcceptSource("ITRI 設備", d.Id, settings, Device.GetValidationError(settings))) entities.Add(ItriDeviceEntity.Create(d));
        }

        topics.Clear();
        foreach (var d in ReadList<EnergyMeterDefinition>(MetersFile, "電流環"))
        {
            var settings = new EnergyMeterSettings(d.Name, d.TopicPrefix, d.BrokerId, d.IntervalMs,
                d.Voltage, d.RunningCurrent, d.StandbyCurrent, d.Reversed);
            if (AcceptSource("電流環", d.Id, settings, EnergyMeter.GetValidationError(settings))) entities.Add(EnergyMeterEntity.Create(d));
        }

        topics.Clear();
        foreach (var d in ReadList<PlcDefinition>(PlcsFile, "PLC"))
        {
            var settings = new PlcSettings(d.Name, d.TopicPrefix, d.BrokerId, d.IntervalMs, d.Tags, d.Category);
            if (AcceptSource("PLC", d.Id, settings, Plc.GetValidationError(settings))) entities.Add(PlcEntity.Create(d));
        }
        return entities;

        bool AcceptSource<T>(string kind, Guid id, T s, string? error) where T : ISourceSettings<T>
        {
            error ??= !brokerIds.Contains(s.BrokerId) ? "使用的 MQTT 連線不存在"
                : topics.Contains((s.BrokerId, s.Topic)) ? $"Topic「{s.Topic}」重複" : null;
            if (!Accept(kind, id, s.Name, error)) return false;
            topics.Add((s.BrokerId, s.Topic));
            return true;
        }

        bool Accept(string kind, Guid id, string name, string? error)
        {
            error ??= id == Guid.Empty ? "沒有 id" : !ids.Add(id) ? "id 重複" : null;
            if (error is null) return true;
            logger.LogError("[Import] 略過{Kind}「{Name}」：{Error}。原始資料保留在 JSON 檔", kind, name, error);
            return false;
        }
    }

    /// <summary>匯入成功後改名保留，不刪除</summary>
    public void Archive(DateTimeOffset now)
    {
        var suffix = $".migrated-{now.ToLocalTime():yyyyMMddHHmmss}";
        foreach (var path in new[] { BrokersFile, DevicesFile, MetersFile, PlcsFile, DevicesDirectory })
        {
            try
            {
                if (File.Exists(path)) File.Move(path, path + suffix);
                else if (Directory.Exists(path)) Directory.Move(path, path + suffix);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 已記錄匯入完成，檔案留在原處也不會再次匯入
                logger.LogWarning(ex, "[Import] 無法將 {Path} 改名保留", path);
            }
        }
    }

    private string Resolve(string path) => Path.GetFullPath(Path.Combine(env.ContentRootPath, path));

    private IEnumerable<string> DeviceFiles() => Directory.Exists(DevicesDirectory)
        ? Directory.EnumerateFiles(DevicesDirectory, "*.json", SearchOption.AllDirectories)
        : [];

    /// <summary>每台設備一個檔案；更早的版本全部存在同一個檔案，相同 id 以前者為準</summary>
    private List<DeviceDefinition> ReadDevices()
    {
        var devices = new Dictionary<Guid, DeviceDefinition>();
        // 同一個 id 有多個檔案時（例如手動複製），採用最近寫入的
        foreach (var path in DeviceFiles().OrderByDescending(File.GetLastWriteTimeUtc))
            if (Parse(path) is { } json && ToDevice(json, path) is { } device) devices.TryAdd(device.Id, device);
        foreach (var json in ReadArray(DevicesFile))
            if (ToDevice(json, DevicesFile) is { } device) devices.TryAdd(device.Id, device);
        return [.. devices.Values.OrderBy(d => d.CreatedAt)];
    }

    private DeviceDefinition? ToDevice(JsonElement json, string path)
    {
        if (Deserialize<DeviceDefinition>(json, path, "ITRI 設備") is not { } device) return null;
        // 舊格式把警報組成一個字串
        if (json.TryGetProperty("alarmHistory", out var history) && history.ValueKind == JsonValueKind.String)
            device.Alarms = [.. AlarmRecord.ParseHistory(history.GetString())];
        return device;
    }

    private IEnumerable<T> ReadList<T>(string path, string kind) where T : class =>
        ReadArray(path).Select(json => Deserialize<T>(json, path, kind)).OfType<T>();

    private IEnumerable<JsonElement> ReadArray(string path)
    {
        if (!File.Exists(path) || Parse(path) is not { } json) return [];
        if (json.ValueKind == JsonValueKind.Array) return json.EnumerateArray();
        logger.LogError("[Import] {Path} 不是清單，略過", path);
        return [];
    }

    private JsonElement? Parse(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "[Import] {Path} 格式錯誤，略過", path);
            return null;
        }
    }

    private T? Deserialize<T>(JsonElement json, string path, string kind) where T : class
    {
        try
        {
            return json.Deserialize<T>(Json);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "[Import] {Path} 有一筆{Kind}格式錯誤，略過", path, kind);
            return null;
        }
    }
}
