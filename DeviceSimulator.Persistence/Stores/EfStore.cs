using DeviceSimulator.Persistence.Entities;
using MqttBrokerManagement;
using Npgsql;

namespace DeviceSimulator.Persistence.Stores;

/// <summary>各資料表存檔的共用流程，每次操作使用獨立的 DbContext</summary>
internal abstract class EfStore<TEntity, TDefinition>(IDbContextFactory<SimulatorDbContext> factory)
    : IDefinitionStore<TDefinition> where TEntity : BaseEntity
{
    /// <summary>查詢時要一併載入的關聯資料</summary>
    protected virtual IQueryable<TEntity> Include(IQueryable<TEntity> query) => query;

    protected abstract Guid IdOf(TDefinition definition);
    protected abstract TEntity Create(TDefinition definition);
    protected abstract void Update(TEntity entity, TDefinition definition);
    protected abstract TDefinition ToDefinition(TEntity entity);

    public IReadOnlyList<TDefinition> Load()
    {
        using var db = factory.CreateDbContext();
        return [.. Include(db.Set<TEntity>().AsNoTracking()).OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
            .AsEnumerable().Select(ToDefinition)];
    }

    public void Save(IReadOnlyCollection<TDefinition> items)
    {
        try
        {
            Write(items);
        }
        catch (DbUpdateException ex) when (items.Count > 1 && ex.InnerException is PostgresException)
        {
            // 其中一筆的內容被資料庫拒絕，改成逐筆存檔，不影響其他筆
            var errors = new List<Exception>();
            foreach (var item in items)
            {
                try
                {
                    Write([item]);
                }
                catch (DbUpdateException e)
                {
                    errors.Add(e);
                }
            }
            if (errors.Count > 0) throw new AggregateException(errors);
        }
    }

    public void Delete(Guid id)
    {
        using var db = factory.CreateDbContext();
        db.Set<TEntity>().Where(x => x.Id == id).ExecuteDelete(); // 子資料由資料庫一併刪除
    }

    private void Write(IReadOnlyCollection<TDefinition> items)
    {
        using var db = factory.CreateDbContext();
        var ids = items.Select(IdOf).ToList();
        var existing = Include(db.Set<TEntity>()).Where(x => ids.Contains(x.Id)).ToDictionary(x => x.Id);
        foreach (var item in items)
        {
            if (existing.TryGetValue(IdOf(item), out var entity)) Update(entity, item);
            else db.Add(Create(item));
        }
        db.SaveChanges();
    }
}
