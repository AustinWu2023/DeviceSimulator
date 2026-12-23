namespace DeviceSimulator.Persistence;

/// <summary>對應設定檔的 Database 區段</summary>
public sealed class DatabaseOptions
{
    /// <summary>連線字串的名稱（ConnectionStrings:DeviceSimulator）</summary>
    public const string ConnectionName = "DeviceSimulator";

    /// <summary>資料庫是空的時，建立範例設備（預設不發送）</summary>
    public bool SeedDemoData { get; set; } = true;

    /// <summary>啟動時等待資料庫的秒數，超過仍連不上就停止啟動</summary>
    public int StartupTimeoutSeconds { get; set; } = 30;
}

/// <summary>對應設定檔的 Storage 區段。相對路徑以 ContentRoot 為基準，容器內為 /app</summary>
public sealed class StorageOptions
{
    /// <summary>加密 MQTT 密碼的金鑰，遺失後要重新輸入密碼</summary>
    public string KeysDirectory { get; set; } = "data/keys";

    // 以下是改用資料庫之前的 JSON 存檔，只在第一次啟動時匯入
    public string BrokersFile { get; set; } = "data/brokers.json";
    public string DevicesDirectory { get; set; } = "data/devices";
    public string DevicesFile { get; set; } = "data/devices.json";
    public string CurrentLoopsFile { get; set; } = "data/current-loops.json";
    public string PlcsFile { get; set; } = "data/plcs.json";
}
