namespace DeviceSimulator.Persistence.Entities;

/// <summary>已經執行過的初始資料，避免使用者刪掉範例後，重啟又被加回來</summary>
public sealed class SeedHistoryEntity
{
    public const string JsonImport = "json-import";
    public const string Demo = "demo-v1";
    public const string Accounts = "accounts-v1";

    private SeedHistoryEntity() { }

    internal SeedHistoryEntity(string key, DateTimeOffset now)
    {
        Key = key;
        AppliedAt = now.ToUniversalTime();
    }

    public string Key { get; private set; } = "";
    public DateTimeOffset AppliedAt { get; private set; }
}
