using Microsoft.Extensions.Logging.Abstractions;
using ItriCncSimulator.Models;
using ItriCncSimulator.Persistence;

namespace ItriCncSimulator.Tests;

public sealed class JsonFolderDeviceStoreTests : IDisposable
{
    private static readonly Guid Line2 = Guid.Parse("5e6f7a8b-0000-0000-0000-000000000001");

    private readonly string _dir = Directory.CreateTempSubdirectory("mockcnc-").FullName;
    private string _line2Name = "Line 2";

    private string Root => Path.Combine(_dir, "devices");
    private string Legacy => Path.Combine(_dir, "devices.json");

    private JsonFolderDeviceStore NewStore() => new(Root, Legacy, _ => _line2Name, NullLogger.Instance);

    private static DeviceDefinition Definition(string id, string name, Guid? broker = null, int minute = 0) => new()
    {
        Id = Guid.Parse($"{id}-0000-0000-0000-000000000000"), Name = name, BrokerId = broker, IntervalMs = 1000,
        AlarmHistory = "1001 主軸過載", CreatedAt = new DateTimeOffset(2026, 1, 1, 8, minute, 0, TimeSpan.Zero)
    };

    private string[] Files() => Directory.Exists(Root)
        ? Directory.GetFiles(Root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray()
        : [];

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Each_broker_has_a_folder_and_each_device_a_file()
    {
        var store = NewStore();
        store.Save(Definition("22222222", "CNC-02", Line2, minute: 2));
        store.Save(Definition("11111111", "CNC-01", minute: 1));

        Assert.Equal(["Line 2_5e6f7a8b/CNC-02_22222222.json", "default/CNC-01_11111111.json"], Files());
        Assert.Contains("主軸過載", File.ReadAllText(Path.Combine(Root, "default/CNC-01_11111111.json")));

        var loaded = NewStore().Load();
        Assert.Equal(["CNC-01", "CNC-02"], loaded.Select(d => d.Name)); // 依建立時間排序
        Assert.Equal(Line2, loaded[1].BrokerId);
    }

    [Fact]
    public void Renaming_or_moving_a_device_leaves_no_old_file_or_empty_folder()
    {
        NewStore().Save(Definition("11111111", "CNC-01"));
        var store = NewStore();
        store.Load();

        store.Save(Definition("11111111", "cnc-01")); // 只改大小寫，在不分大小寫的檔案系統也不能遺失
        Assert.Equal("cnc-01", Assert.Single(NewStore().Load()).Name);

        store.Save(Definition("11111111", "CNC-99", Line2));
        Assert.Equal(["Line 2_5e6f7a8b/CNC-99_11111111.json"], Files());
        Assert.False(Directory.Exists(Path.Combine(Root, "default")));

        _line2Name = "Line B";
        store.Save(Definition("11111111", "CNC-99", Line2));
        Assert.Equal(["Line B_5e6f7a8b/CNC-99_11111111.json"], Files());
    }

    [Fact]
    public void Delete_removes_only_that_device()
    {
        var store = NewStore();
        store.Save(Definition("11111111", "CNC-01"));
        store.Save(Definition("22222222", "CNC-02", Line2));

        store.Delete(Definition("22222222", "").Id);
        Assert.Equal(["default/CNC-01_11111111.json"], Files());
        Assert.False(Directory.Exists(Path.Combine(Root, "Line 2_5e6f7a8b")));
    }

    [Fact]
    public void Names_unsafe_for_files_still_round_trip()
    {
        var store = NewStore();
        var name = "..\\a:b*?" + new string('機', 90);
        store.Save(Definition("11111111", name));

        Assert.StartsWith("default/.._a_b__機", Assert.Single(Files()));
        Assert.Equal(name, Assert.Single(NewStore().Load()).Name);
    }

    [Fact]
    public void Corrupt_file_is_backed_up_without_affecting_other_devices()
    {
        var store = NewStore();
        store.Save(Definition("11111111", "CNC-01"));
        store.Save(Definition("22222222", "CNC-02"));
        File.WriteAllText(Path.Combine(Root, "default/CNC-02_22222222.json"), "{ broken");

        Assert.Equal("CNC-01", Assert.Single(NewStore().Load()).Name);
        Assert.Contains(Files(), f => f.StartsWith("default/CNC-02_22222222.json.corrupt-"));
    }

    [Fact]
    public void Legacy_single_file_is_split_once_and_kept_as_backup()
    {
        File.WriteAllText(Legacy, """
            [
              {"id":"11111111-0000-0000-0000-000000000000","name":"CNC-01","state":"Paused","partCount":7,"runtime":"00:09:32.0509960"},
              {"id":"22222222-0000-0000-0000-000000000000","name":"CNC-02","brokerId":"5e6f7a8b-0000-0000-0000-000000000001"}
            ]
            """);

        Assert.Equal(2, NewStore().Load().Count);
        Assert.Equal(["Line 2_5e6f7a8b/CNC-02_22222222.json", "default/CNC-01_11111111.json"], Files());
        Assert.False(File.Exists(Legacy));
        Assert.Single(Directory.GetFiles(_dir, "devices.json.migrated-*"));

        var again = NewStore().Load();
        Assert.Equal(2, again.Count);
        Assert.Equal(7, again.Single(d => d.Name == "CNC-01").PartCount);
    }
}
