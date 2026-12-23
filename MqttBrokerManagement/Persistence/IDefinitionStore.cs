namespace MqttBrokerManagement;

/// <summary>
/// 存檔介面，MQTT 連線與各模組的設備共用，由主程式註冊實作。
/// 不需要是執行緒安全的，由各個 Manager 負責加鎖。
/// </summary>
public interface IDefinitionStore<TDefinition>
{
    /// <summary>依建立時間排序</summary>
    IReadOnlyList<TDefinition> Load();

    /// <summary>新增或更新，沒有列出的項目不受影響</summary>
    void Save(IReadOnlyCollection<TDefinition> items);

    /// <summary>不存在時不做任何事</summary>
    void Delete(Guid id);
}
