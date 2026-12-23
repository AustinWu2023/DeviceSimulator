using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MqttBrokerManagement;

namespace DeviceSimulator.Persistence.Tests;

/// <summary>每個測試使用獨立的資料庫與暫存資料夾</summary>
public abstract class DatabaseTest : IDisposable
{
    protected static readonly DateTimeOffset T0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    private readonly List<ServiceProvider> _providers = [];

    protected string ConnectionString { get; } = TestDatabase.Create();
    protected string Root { get; } = Directory.CreateTempSubdirectory("persistence-tests-").FullName;

    /// <summary>模擬重新啟動：全新的服務，相同的資料庫與檔案</summary>
    protected IServiceProvider NewServices(params (string Key, string Value)[] settings)
    {
        var values = new Dictionary<string, string?> { ["ConnectionStrings:DeviceSimulator"] = ConnectionString };
        foreach (var (key, value) in settings) values[key] = value;
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var provider = PersistenceServices.Build(config, Root, new ManualTime(T0));
        _providers.Add(provider);
        return provider;
    }

    protected static IDefinitionStore<T> Store<T>(IServiceProvider services) => services.GetRequiredService<IDefinitionStore<T>>();
    protected IDefinitionStore<T> NewStore<T>() => Store<T>(NewServices());

    protected static SimulatorDbContext NewContext(IServiceProvider services) =>
        services.GetRequiredService<IDbContextFactory<SimulatorDbContext>>().CreateDbContext();

    protected T Scalar<T>(string sql) => TestDatabase.Scalar<T>(ConnectionString, sql);
    protected long Count(string table) => Scalar<long>($"SELECT count(*) FROM {table}");

    /// <summary>比對所有欄位，新增欄位時忘記存檔就會失敗</summary>
    protected static void AssertSame<T>(T expected, T actual) =>
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));

    public void Dispose()
    {
        foreach (var p in _providers) p.Dispose();
        TestDatabase.Drop(ConnectionString);
        Directory.Delete(Root, recursive: true);
        GC.SuppressFinalize(this);
    }
}
