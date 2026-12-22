namespace ItriCncSimulator.Options;

public sealed class StorageOptions
{
    /// <summary>
    /// 模擬設備存檔資料夾，每個 MQTT 連線一個子資料夾、每台設備一個 JSON 檔（相對路徑以 ContentRoot 為基準，容器內為 /app）
    /// </summary>
    public string DevicesDirectory { get; set; } = "data/devices";

    /// <summary>
    /// 舊版的設備存檔（所有設備在同一個檔案），存在時於啟動時自動轉成新格式
    /// </summary>
    public string DevicesFile { get; set; } = "data/devices.json";
}
