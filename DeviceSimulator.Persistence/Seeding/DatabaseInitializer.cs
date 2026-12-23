using System.Diagnostics;
using DeviceSimulator.Persistence.Entities;
using ItriCncSimulator.Simulation;
using Microsoft.Extensions.Options;
using Npgsql;

namespace DeviceSimulator.Persistence.Seeding;

/// <summary>啟動時建立或更新資料表與預設帳號，資料庫沒有設備時匯入舊的 JSON 存檔或建立範例設備</summary>
internal sealed class DatabaseInitializer(
    IDbContextFactory<SimulatorDbContext> factory, JsonImporter importer, AccountSeeder accounts, IMachineSignals signals,
    IOptions<DatabaseOptions> options, TimeProvider time, ILogger<DatabaseInitializer> logger)
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await MigrateAsync(db, ct);
        await accounts.SeedAsync(db, ct);
        await SeedAsync(db, ct);
    }

    /// <summary>資料庫可能比網站晚啟動完成，連不上時等待並重試</summary>
    private async Task MigrateAsync(SimulatorDbContext db, CancellationToken ct)
    {
        var target = $"{db.Database.GetDbConnection().DataSource}/{db.Database.GetDbConnection().Database}";
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                await db.Database.MigrateAsync(ct);
                logger.LogInformation("[Database] 已連線並更新資料表：{Target}", target);
                return;
            }
            catch (NpgsqlException ex) when (ex.IsTransient && waited.Elapsed.TotalSeconds < options.Value.StartupTimeoutSeconds)
            {
                logger.LogWarning("[Database] 尚未連上 {Target}，稍後重試：{Error}", target, ex.Message);
                await Task.Delay(RetryDelay, ct);
            }
            catch (NpgsqlException ex)
            {
                logger.LogCritical("[Database] 無法使用資料庫 {Target}，停止啟動：{Error}", target, ex.Message);
                throw;
            }
        }
    }

    private async Task SeedAsync(SimulatorDbContext db, CancellationToken ct)
    {
        if (await db.SeedHistories.AnyAsync(h => h.Key != SeedHistoryEntity.Accounts, ct)) return;
        if (await HasDataAsync(db, ct))
        {
            if (importer.HasFiles) logger.LogWarning("[Import] 資料庫已有設備，不匯入 JSON 存檔");
            return;
        }

        var now = time.GetUtcNow();
        if (importer.HasFiles)
        {
            var entities = importer.Read();
            await SaveAsync(db, entities, SeedHistoryEntity.JsonImport, now, ct);
            importer.Archive(now);
            logger.LogInformation("[Import] 已從 JSON 存檔匯入 {Count} 筆，原始檔案改名保留", entities.Count);
        }
        else if (options.Value.SeedDemoData)
        {
            await SaveAsync(db, DemoData.Create(signals, now), SeedHistoryEntity.Demo, now, ct);
            logger.LogInformation("[Database] 已建立範例設備，預設不發送");
        }
    }

    private static async Task<bool> HasDataAsync(SimulatorDbContext db, CancellationToken ct) =>
        await db.Brokers.AnyAsync(ct) || await db.ItriDevices.AnyAsync(ct)
        || await db.EnergyMeters.AnyAsync(ct) || await db.Plcs.AnyAsync(ct);

    /// <summary>資料與執行紀錄在同一個交易，失敗時全部取消，下次啟動再試</summary>
    private static async Task SaveAsync(SimulatorDbContext db, IEnumerable<BaseEntity> entities, string key,
        DateTimeOffset now, CancellationToken ct)
    {
        db.AddRange(entities);
        db.SeedHistories.Add(new SeedHistoryEntity(key, now));
        await db.SaveChangesAsync(ct);
    }
}
