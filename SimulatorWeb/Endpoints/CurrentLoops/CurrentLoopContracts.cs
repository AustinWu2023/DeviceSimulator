using EnergyMeterSimulator.Models;
using EnergyMeterSimulator.Simulation;
using MqttBrokerManagement;

// API 網址為 /api/power-analyzers（舊網址 /api/current-loops 仍可呼叫）；欄位沿用既有名稱 CurrentLoop，已有呼叫端使用；程式內部的正式名稱是 EnergyMeter
namespace SimulatorWeb.Endpoints.CurrentLoops;

/// <summary>電流環可設定的欄位。新增時不帶則用預設值，編輯時不帶則維持原值</summary>
public abstract class CurrentLoopFields
{
    /// <summary>電流環名稱，是 Topic 的最後一段（新增時留空則自動命名為 meter-xx）</summary>
    public string? Name { get; set; }

    /// <summary>Topic 前綴（新增時不帶則由 MQTT 連線的預設前綴推算，例：factory/line1/finder）</summary>
    public string? TopicPrefix { get; set; }

    /// <summary>MQTT 連線 Id（新增時不帶則使用預設連線）</summary>
    public Guid? BrokerId { get; set; }

    /// <summary>發送間隔（秒），1～3600</summary>
    public double? IntervalSeconds { get; set; }

    /// <summary>標稱電壓（V），預設 220</summary>
    public double? Voltage { get; set; }

    /// <summary>運轉時的最大電流（A），預設 10，上限 100</summary>
    public double? RunningCurrent { get; set; }

    /// <summary>待機電流（A），預設 1.5，不可超過運轉電流</summary>
    public double? StandbyCurrent { get; set; }

    /// <summary>電流環反接：功率、功率因數為負值，累計用電量遞減</summary>
    public bool? Reversed { get; set; }

    internal EnergyMeterSettings ApplyTo(EnergyMeterSettings current) => new(
        Name ?? current.Name,
        TopicPrefix ?? current.TopicPrefix,
        BrokerId ?? current.BrokerId,
        IntervalSeconds is { } sec ? PublishInterval.FromSeconds(sec) : current.IntervalMs,
        Voltage ?? current.Voltage,
        RunningCurrent ?? current.RunningCurrent,
        StandbyCurrent ?? current.StandbyCurrent,
        Reversed ?? current.Reversed);
}

/// <summary>新增電流環</summary>
public sealed class CreateCurrentLoopRequest : CurrentLoopFields
{
    /// <summary>起始累計用電量（kWh），預設 0；要接續真實電表時填入它最後的讀值</summary>
    public double? InitialEnergy { get; set; }
}

/// <summary>編輯電流環，不帶的欄位維持原值</summary>
public sealed class UpdateCurrentLoopRequest : CurrentLoopFields
{
    /// <summary>電流環 Id（路由參數）</summary>
    public Guid Id { get; set; }
}

/// <summary>只帶路由參數 Id 的請求</summary>
public sealed class CurrentLoopIdRequest
{
    /// <summary>電流環 Id（路由參數）</summary>
    public Guid Id { get; set; }
}

/// <summary>電流環</summary>
/// <param name="Id">電流環 Id</param>
/// <param name="Name">名稱</param>
/// <param name="TopicPrefix">Topic 前綴</param>
/// <param name="Topic">發送的 Topic（前綴 + 名稱）</param>
/// <param name="BrokerId">MQTT 連線 Id</param>
/// <param name="BrokerName">MQTT 連線名稱</param>
/// <param name="IntervalSeconds">發送間隔（秒）</param>
/// <param name="Voltage">標稱電壓（V）</param>
/// <param name="RunningCurrent">運轉電流（A）</param>
/// <param name="StandbyCurrent">待機電流（A）</param>
/// <param name="Reversed">是否反接</param>
/// <param name="State">用電狀態：Off 停機 / Standby 待機 / Running 運轉</param>
/// <param name="PublishEnabled">是否發送資料（false 代表模擬電表斷線）</param>
/// <param name="TotalEnergy">目前的累計用電量（kWh）</param>
/// <param name="LastPublishedAt">最近一次發送成功的時間</param>
/// <param name="LastError">最近一次發送的錯誤訊息（成功時為 null）</param>
/// <param name="LastMessage">最近一次發送的訊息內容（電流單位為 mA）</param>
public sealed record CurrentLoopResponse(
    Guid Id,
    string Name,
    string TopicPrefix,
    string Topic,
    Guid BrokerId,
    string BrokerName,
    double IntervalSeconds,
    double Voltage,
    double RunningCurrent,
    double StandbyCurrent,
    bool Reversed,
    LoadState State,
    bool PublishEnabled,
    double TotalEnergy,
    DateTimeOffset? LastPublishedAt,
    string? LastError,
    FinderPayload? LastMessage)
{
    public static CurrentLoopResponse From(EnergyMeterSnapshot m) => new(
        m.Id, m.Settings.Name, m.Settings.TopicPrefix, m.Settings.Topic, m.Settings.BrokerId, m.BrokerName,
        m.Settings.IntervalMs / 1000.0, m.Settings.Voltage, m.Settings.RunningCurrent, m.Settings.StandbyCurrent,
        m.Settings.Reversed, m.State, m.PublishEnabled, Math.Round(m.TotalEnergy, 6),
        m.LastPublishedAt, m.LastError, m.LastData);
}
