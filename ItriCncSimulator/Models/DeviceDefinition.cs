namespace ItriCncSimulator.Models;

/// <summary>
/// 模擬設備的生產狀態（由使用者在 Web UI 手動切換）
/// </summary>
public enum ProductionState
{
    /// <summary>待機（生產結束，PartCount 歸零）</summary>
    Idle,

    /// <summary>生產中（每個發送間隔 PartCount +1）</summary>
    Running,

    /// <summary>暫停中（PartCount 停止累加）</summary>
    Paused
}

/// <summary>
/// 模擬設備的存檔格式（JSON），重啟後由 <see cref="ItriCncSimulator.Simulation.Device.Restore"/> 還原。
/// 只是資料載體，業務規則在 <see cref="ItriCncSimulator.Simulation.Device"/>。
/// </summary>
public sealed class DeviceDefinition
{
    public Guid Id { get; set; }

    /// <summary>設備名稱，同時是 Topic 中的設備層級</summary>
    public string Name { get; set; } = "";

    /// <summary>Topic 前綴，例：factory/line1（可為空）</summary>
    public string TopicPrefix { get; set; } = "";

    /// <summary>要發送到哪個 MQTT 連線；null 代表系統預設連線（設定檔中的 MQTT）</summary>
    public Guid? BrokerId { get; set; }

    /// <summary>發送間隔（毫秒）</summary>
    public int IntervalMs { get; set; } = 5000;

    public ProductionState State { get; set; } = ProductionState.Idle;

    /// <summary>是否發送資料；關閉時模擬機台關機 / 離線（舊版資料沒有此欄位，預設為開啟）</summary>
    public bool PublishEnabled { get; set; } = true;

    /// <summary>上次存檔時的 PartCount（生產中時，實際值 = 此值 + 之後經過的發送間隔數）</summary>
    public int PartCount { get; set; }

    /// <summary>上次存檔時的累計開機時間（舊版資料沒有此欄位，從 0 開始）</summary>
    public TimeSpan Runtime { get; set; }

    /// <summary>上次存檔時的累積加工時間（舊版資料沒有此欄位，從 0 開始）</summary>
    public TimeSpan OperationTime { get; set; }

    /// <summary>加工程式名稱（舊版資料沒有此欄位，還原時重新產生）</summary>
    public string? Program { get; set; }

    /// <summary>警報紀錄，格式同 alarmhistory（舊版資料沒有此欄位，或只存一筆，都可還原）</summary>
    public string? AlarmHistory { get; set; }

    /// <summary>發生中的警報碼；null 代表沒有警報（舊版資料沒有此欄位）</summary>
    public string? ActiveAlarmCode { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
