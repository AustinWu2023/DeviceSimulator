namespace ItriCncSimulator.Models.ITRI;

public class Controller
{
    public int OperatingMode { get; set; } = default!; // 機台目前加工模式 0：JOG(寸動) 1：MDI(手動) 2：MEM(自動)
    public int OperatingStatus { get; set; }= default!; // 機台目前運行狀態 0：準備就緒 1：暫停中 2：運行中 3：等待中 4：中斷
    public bool AlarmStatus { get; set; } = default!; // 機台目前警報狀態 false：無警報 true：有警報
    public TimeSpan Runtime { get; set; } = default!; // 累計開機時間
    public TimeSpan OperationTime { get; set; } = default!; // 累積加工時間，只有生產中才增加
    public TimeSpan CycleTime { get; set; } = default!; // 單次累計加工時間 
    public int PartCount { get; set; } = default!; // 累計完工次數
    public string CurrentBlock { get; set; } = String.Empty; // 當前執行內容（NC code），待機時為空字串
    public string AlarmHistory { get; set; } = String.Empty; // 警報紀錄，格式同實際設備：每筆「時間| 警報碼| 等級 | 訊息」，多筆以 ; 分隔，最舊的在最前面，最多 10 筆；尚未發生過警報時為空字串
    public string Program { get; set; } = String.Empty; // 目前加工程式名稱（例：O1001）
}