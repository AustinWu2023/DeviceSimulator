namespace MqttBrokerManagement;

/// <summary>模擬設備的設定中，由 <see cref="SourceManager{TSource,TSettings,TData,TJob,TSnapshot}"/> 處理的部分</summary>
public interface ISourceSettings<TSelf> where TSelf : ISourceSettings<TSelf>
{
    string Name { get; }
    Guid BrokerId { get; }

    /// <summary>設備的 Topic（前綴 + 名稱），同一個 MQTT 連線內不可重複</summary>
    string Topic { get; }

    TSelf Normalized();
    TSelf WithName(string name);
}

/// <summary>一台模擬設備（充血模型）：自己負責狀態、發送排程與產生資料，不處理執行緒安全與存檔</summary>
public interface ISource<TSettings, TData> where TData : class
{
    Guid Id { get; }
    TSettings Settings { get; }

    void Reconfigure(TSettings settings, DateTimeOffset now);

    /// <summary>到了發送時間時產生資料並排定下一次，否則回傳 null</summary>
    TData? TakeDueMessage(DateTimeOffset now);

    /// <summary>記錄發送結果，error 為 null 代表成功</summary>
    void RecordPublish(TData data, DateTimeOffset at, string? error);
}
