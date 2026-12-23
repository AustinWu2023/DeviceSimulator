namespace DeviceSimulator.Persistence.Entities;

/// <summary>
/// 資料表對應類別的共同基底。屬性都不能從外部修改，只能透過各類別的方法改變。
/// 不可建立 DbSet 或呼叫 <c>modelBuilder.Entity&lt;BaseEntity&gt;()</c>，否則 EF Core 會把子類別合併成同一張表。
/// </summary>
public abstract class BaseEntity
{
    protected BaseEntity() { } // EF Core 使用

    protected BaseEntity(Guid id, DateTimeOffset createdAt)
    {
        Id = id;
        CreatedAt = createdAt.ToUniversalTime(); // timestamptz 只接受 UTC
    }

    public Guid Id { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>最後存檔時間，由 <see cref="SimulatorDbContext"/> 在寫入時自動填入</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    internal void MarkUpdated(DateTimeOffset now) => UpdatedAt = now.ToUniversalTime();
}
