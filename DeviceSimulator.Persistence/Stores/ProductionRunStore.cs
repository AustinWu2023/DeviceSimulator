using DeviceSimulator.Persistence.Entities;
using MqttBrokerManagement;
using Npgsql;

namespace DeviceSimulator.Persistence.Stores;

internal sealed class ProductionRunStore(IDbContextFactory<SimulatorDbContext> factory, TimeProvider time)
    : IProductionRunStore, IProductionRunQuery
{
    public IReadOnlyList<ProductionRunDefinition> LoadOpen(ProductionSourceType sourceType)
    {
        using var db = factory.CreateDbContext();
        return [.. db.ProductionRuns.AsNoTracking().Where(r => r.SourceType == sourceType && r.EndedAt == null)
            .AsEnumerable().Select(r => r.ToDefinition())];
    }

    public void Save(IReadOnlyCollection<ProductionRunDefinition> runs)
    {
        // 同一台設備的前一筆要先結束，才能新增下一筆進行中的紀錄
        var ordered = runs.OrderBy(r => r.EndedAt is null).ThenBy(r => r.StartedAt).ToList();
        try
        {
            using var db = factory.CreateDbContext();
            using var transaction = db.Database.BeginTransaction();
            foreach (var group in ordered.GroupBy(r => r.EndedAt is null)) Write(db, [.. group]);
            transaction.Commit();
        }
        catch (DbUpdateException ex) when (ordered.Count > 1 && ex.InnerException is PostgresException)
        {
            SaveOneByOne(ordered);
        }
    }

    /// <summary>其中一筆的內容被資料庫拒絕時，不影響其他筆</summary>
    private void SaveOneByOne(IEnumerable<ProductionRunDefinition> runs)
    {
        var errors = new List<Exception>();
        foreach (var run in runs)
        {
            try
            {
                using var db = factory.CreateDbContext();
                Write(db, [run]);
            }
            catch (DbUpdateException e)
            {
                errors.Add(e);
            }
        }
        if (errors.Count > 0) throw new AggregateException(errors);
    }

    private void Write(SimulatorDbContext db, IReadOnlyCollection<ProductionRunDefinition> runs)
    {
        var now = time.GetUtcNow();
        var ids = runs.Select(r => r.Id).ToList();
        var existing = db.ProductionRuns.Where(r => ids.Contains(r.Id)).ToDictionary(r => r.Id);
        foreach (var run in runs)
        {
            if (existing.TryGetValue(run.Id, out var entity)) entity.Update(run, now);
            else db.Add(ProductionRunEntity.Create(run, now));
        }
        db.SaveChanges();
    }

    // ---------- 查詢 ----------

    public async Task<ProductionRunPage> ListAsync(ProductionRunFilter filter, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var query = Filter(db, filter);
        var total = await query.CountAsync(ct);
        var runs = await query.OrderByDescending(r => r.StartedAt).ThenBy(r => r.Id)
            .Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToListAsync(ct);
        return new([.. runs.Select(r => r.ToDefinition())], total);
    }

    public async Task<IReadOnlyList<ProductionSummary>> SummarizeAsync(ProductionRunFilter filter, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await Filter(db, filter).GroupBy(r => r.SourceId).Select(g => new ProductionSummary(
            g.Key, g.OrderByDescending(r => r.StartedAt).Select(r => r.SourceName).First(), g.Count(),
            g.Sum(r => r.PartCount), g.Sum(r => r.ActiveSeconds), g.Sum(r => r.PausedSeconds), g.Sum(r => r.AlarmCount))).ToListAsync(ct);
    }

    private static IQueryable<ProductionRunEntity> Filter(SimulatorDbContext db, ProductionRunFilter filter)
    {
        var query = db.ProductionRuns.AsNoTracking();
        if (filter.SourceId is { } sourceId) query = query.Where(r => r.SourceId == sourceId);
        if (filter.SourceType is { } type) query = query.Where(r => r.SourceType == type);
        if (filter.Status is { } status) query = query.Where(r => r.Status == status);
        if (filter.From?.ToUniversalTime() is { } from) query = query.Where(r => r.StartedAt >= from);
        if (filter.To?.ToUniversalTime() is { } to) query = query.Where(r => r.StartedAt < to);
        return query;
    }

    public async Task<ProductionRunDefinition?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var run = await db.ProductionRuns.AsNoTracking().Include(r => r.Events).FirstOrDefaultAsync(r => r.Id == id, ct);
        return run?.ToDefinition();
    }

    public async Task<IReadOnlyList<ProductionSource>> ListSourcesAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var latest = await db.ProductionRuns.AsNoTracking().GroupBy(r => r.SourceId)
            .Select(g => g.OrderByDescending(r => r.StartedAt).Select(r => new { r.SourceId, r.SourceType, r.SourceName }).First())
            .ToListAsync(ct);
        return [.. latest.Select(r => new ProductionSource(r.SourceId, r.SourceType, r.SourceName))
            .OrderBy(s => s.Type).ThenBy(s => s.Name, StringComparer.Ordinal)];
    }
}
