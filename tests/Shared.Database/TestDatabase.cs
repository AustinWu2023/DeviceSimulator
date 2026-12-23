using DeviceSimulator.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Tests.Shared;

/// <summary>
/// 測試用的 PostgreSQL：每個測試專案啟動一個容器（需要 Docker），結束後自動移除。
/// 每個測試使用獨立的資料庫，從已建好資料表的範本複製，不用每次都執行 Migration。
/// </summary>
internal static class TestDatabase
{
    private const string Template = "simulator_template";

    private static readonly Lazy<string> Server = new(() => Task.Run(StartAsync).GetAwaiter().GetResult());

    /// <summary>建立已有資料表、沒有資料的資料庫，回傳連線字串</summary>
    public static string Create() => Create($"TEMPLATE {Template}");

    /// <summary>建立完全空白的資料庫，回傳連線字串</summary>
    public static string CreateEmpty() => Create("");

    public static void Drop(string connectionString) =>
        Execute(Server.Value, $"DROP DATABASE {new NpgsqlConnectionStringBuilder(connectionString).Database} WITH (FORCE)");

    public static void Execute(string connectionString, string sql)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    public static T Scalar<T>(string connectionString, string sql)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        return (T)command.ExecuteScalar()!;
    }

    private static string Create(string options)
    {
        var name = $"test_{Guid.NewGuid():N}";
        Execute(Server.Value, $"CREATE DATABASE {name} {options}");
        return ConnectionTo(Server.Value, name);
    }

    // 關閉連線池，測試結束後才能立即刪除資料庫，也不會佔滿連線數
    private static string ConnectionTo(string server, string database) =>
        new NpgsqlConnectionStringBuilder(server) { Database = database, Pooling = false }.ConnectionString;

    private static async Task<string> StartAsync()
    {
        var container = new PostgreSqlBuilder("postgres:17-alpine")
            // 用完即丟，不需要確保寫入磁碟，測試會快很多
            .WithCommand("-c", "fsync=off", "-c", "synchronous_commit=off", "-c", "full_page_writes=off")
            .Build();
        await container.StartAsync();
        var server = ConnectionTo(container.GetConnectionString(), "postgres");
        Execute(server, $"CREATE DATABASE {Template}");

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DeviceSimulator"] = ConnectionTo(server, Template),
            ["Database:SeedDemoData"] = "false"
        }).Build();
        var directory = Directory.CreateTempSubdirectory("simulator-template-").FullName;
        try
        {
            await using var services = PersistenceServices.Build(config, directory);
            await services.InitializeDatabaseAsync();
            // 預設帳號由每個測試自己啟動時建立，才能測試不同的設定
            Execute(ConnectionTo(server, Template), "TRUNCATE users, seed_histories");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
        return server;
    }
}

/// <summary>只有存檔功能的服務，不啟動網站與背景發送</summary>
internal static class PersistenceServices
{
    public static ServiceProvider Build(IConfiguration config, string contentRoot, TimeProvider? time = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(config);
        services.AddSingleton<IHostEnvironment>(new TestEnvironment(contentRoot));
        services.AddSingleton(time ?? TimeProvider.System);
        services.AddSingleton<ItriCncSimulator.Simulation.IMachineSignals, ItriCncSimulator.Simulation.RandomMachineSignals>();
        services.AddSimulatorPersistence(config);
        return services.BuildServiceProvider();
    }

    private sealed class TestEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = root;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
