# 系統架構、模擬流程與限制

## 整體架構

一個 ASP.NET Core（.NET 10）行程同時提供 Web UI、REST API 與背景發送。啟動專案是 `SimulatorWeb`，各模擬模組是類別庫，彼此不相依，共用 `MqttBrokerManagement` 的 MQTT 連線（新增或移除模組見 [modules.md](modules.md)）：

![整體架構：使用者透過 SimulatorWeb 管理 ITRI 設備、電流環、PLC 與 MQTT 連線；三個 Worker 向各自的 Manager 取出到期的資料，交給共用的 MqttBrokerManager 發送到 MQTT Broker；設備、電流環、PLC 與連線各自存在 PostgreSQL 的資料表，ITRI 設備與 CNC 另有生產紀錄；三個 Worker 也會把每次發送的數值交給 TelemetryWriter 寫入 InfluxDB 3（選用）；SimulatorWeb 的 AI 助理會向本機的 Ollama 提問（選用）](images/architecture.png)

本機開發可以用 Aspire（`DeviceSimulator.AppHost`）啟動網站，並視需要一併啟動 PostgreSQL 與 MQTT Broker，做法見 [development.md](development.md#使用-aspire-執行建議)。它只負責啟動，不影響上圖的架構，部署時也不會用到。

存檔由 `DeviceSimulator.Persistence` 統一處理，資料表說明見 [database-design.md](database-design.md)。每次發送的數值可以另外存進 InfluxDB 3（選用），設計見 [production-history-design.md](production-history-design.md#第二階段設備數據)。AI 助理也是選用功能，只在本機使用，設計見 [ai-assistant-design.md](ai-assistant-design.md)。圖的更新方式見 [development.md](development.md#更新架構圖)。

> 電流環在程式內部稱為 `EnergyMeter`（電表），避免和英文的 current loop（4–20mA 訊號迴路）混淆。頁面、戰情看板頁籤與 API 的網址為 `power-analyzers`，舊的 `current-loops` 網址仍可使用；API 欄位與設定名稱沿用既有的 `CurrentLoop`，不影響既有的呼叫端。

| 元件 | 位置 | 職責 |
|---|---|---|
| `Device` | `ItriCncSimulator/Simulation/Device.cs` | 設備實體（充血模型）：生產狀態機、PartCount 累加、警報、發送排程、產生要發送的資料、名稱 / 前綴 / 間隔的驗證 |
| `DeviceManager` | `ItriCncSimulator/Simulation/DeviceManager.cs` | 協調者，繼承 `SourceManager`：提供快照給 UI / API、生產與警報操作 |
| `MqttMetrics` | `MqttBrokerManagement/MqttMetrics.cs` | 發送與連線的指標，由 `PublishWorker` 與 MQTT 連線回報，見 [operations.md](operations.md#指標) |
| `PublishWorker` | `MqttBrokerManagement/PublishWorker.cs` | 背景發送的共用流程（Template Method）：每 200ms 取出到期的資料，透過 MqttBrokerManager 發送，再回報結果、定期存檔 |
| `SourceManager` | `MqttBrokerManagement/SourceManager.cs` | 各模組 Manager 的共用流程（Template Method）：執行緒安全（lock）、新增 / 編輯 / 刪除、Topic 不可重複、自動命名、取出到期的資料、定期存檔與失敗重試。設備實體與設定實作 `ISource`、`ISourceSettings` |
| `ItriPublishWorker` | `ItriCncSimulator/ItriPublishWorker.cs` | 繼承 `PublishWorker`，發送 ITRI 設備的資料 |
| `IMachineSignals` | `ItriCncSimulator/Simulation/MachineSignals.cs` | 產生加工模式、Cycle Time、連線狀態與程式名稱（Strategy），目前的實作是隨機值 |
| `AlarmType` | `ItriCncSimulator/Models/AlarmType.cs` | 可觸發的警報種類與等級 |
| `AlarmRecord` | `ItriCncSimulator/Models/AlarmRecord.cs` | 一筆警報紀錄，並轉成下游解析的警報格式 |
| `Broker` | `MqttBrokerManagement/Broker.cs` | MQTT 連線實體（充血模型）：名稱 / Host / Port / 前綴 / 帳密的驗證與正規化、密碼保留規則 |
| `MqttBrokerManager` | `MqttBrokerManagement/MqttBrokerManager.cs` | 協調者：執行緒安全（lock）、存檔、名稱不可重複；每個連線一個 client，背景連線、斷線自動重連（指數退避，最長 30 秒） |
| `TopicMessageBuilder` | `ItriCncSimulator/Infrastructure/MqttMessageBuilder/` | 把一筆 ITRI 資料拆成 11 個 Topic 訊息 |
| Persistence | `DeviceSimulator.Persistence/` | 資料庫存檔（EF Core + PostgreSQL），實作各 Manager 使用的 `IDefinitionStore`；啟動時更新資料表、匯入舊的 JSON 存檔、建立範例設備 |
| Telemetry | `DeviceSimulator.Telemetry/` | 設備數據（選用）：`PublishWorker` 每次發送後把數值放進佇列，背景寫入 InfluxDB 3，並提供趨勢查詢。沒有設定時不記錄 |
| `UserManager` | `DeviceSimulator.Persistence/Accounts/UserManager.cs` | 登入、鎖定、修改密碼與帳號管理。帳號的規則寫在 `UserEntity`（充血模型） |
| 登入與權限 | `SimulatorWeb/Accounts/` | Cookie 登入的設定；`Policies.cs` 是權限規則，頁面、API 與選單共用。設計見 [authentication-design.md](authentication-design.md) |
| 內容記錄 | `SimulatorWeb/Observability/` | 選用，只在本機開發使用：把 AI 助理的對話、API 的內容與歷史查詢的條件寫進追蹤。見 [development.md](development.md#查看查詢與回傳的內容) |
| AI 助理 | `SimulatorWeb/Assistant/` | 選用，只在本機使用：把問題交給 Ollama 的模型，由 `AssistantTools` 檢查權限後執行查詢，再整理成回答。只能查詢。設計見 [ai-assistant-design.md](ai-assistant-design.md) |
| Web UI | `SimulatorWeb/Components/` | 戰情看板、MQTT 連線、ITRI CNC、CNC、PLC、電流環與上方選單的連線狀態每秒重新整理；生產紀錄每 10 秒，數據趨勢手動重新整理 |
| REST API | `SimulatorWeb/Endpoints/` | FastEndpoints + Swagger，與 Web UI 共用同一個 DeviceManager / EnergyMeterManager / PlcManager，結果即時同步 |
| `EnergyMeter` | `EnergyMeterSimulator/Simulation/EnergyMeter.cs` | 電流環實體（充血模型）：用電狀態、累計用電量、最近 5 分鐘的讀值、發送排程與設定驗證 |
| `MachineLoad` | `EnergyMeterSimulator/Simulation/MachineLoad.cs` | 機台用電模型：依電流環 Id、設定、狀態與時間算出電壓、電流、功率因數 |
| `EnergyMeterManager` | `EnergyMeterSimulator/Simulation/EnergyMeterManager.cs` | 協調者，繼承 `SourceManager`：用電狀態與連線操作 |
| `EnergyMeterPublishWorker` | `EnergyMeterSimulator/EnergyMeterPublishWorker.cs` | 繼承 `PublishWorker`，發送電流環的讀值 |
| `Plc` | `PlcSimulator/Simulation/Plc.cs` | PLC 實體（充血模型）：RUN / STOP、點位目前的值、發送排程與設定驗證 |
| `PlcTagRules` | `PlcSimulator/Simulation/PlcTagRules.cs` | 單一點位的規則：型別與變化方式的驗證、起始值、下一個值 |
| `CncMachine` | `PlcSimulator/Simulation/CncMachine.cs` | CNC 類別（FANUC、Mazak、SINUMERIK、三菱 M80 / M800）共用的加工循環：由加工狀態與循環時間推算主軸、進給、座標、件數與狀態訊號 |
| `CncProfile` | `PlcSimulator/Simulation/CncProfile.cs` | 各 CNC 廠牌的差異：狀態文字、可觸發的警報、程式名稱、範例點位 |
| `PlcManager` | `PlcSimulator/Simulation/PlcManager.cs` | 協調者，繼承 `SourceManager`：RUN / STOP、加工狀態、各類別的範例點位 |
| `PlcPublishWorker` | `PlcSimulator/PlcPublishWorker.cs` | 繼承 `PublishWorker`，發送 PLC 的點位 |
| `BrokerUsage` | `MqttBrokerManagement/BrokerUsage.cs` | 加總各模組使用某個 MQTT 連線的設備數（各模組實作 `IBrokerUsage`），用來判斷連線能不能刪除 |
| `TopicRegistry` | `MqttBrokerManagement/TopicRegistry.cs` | 記錄各模組實際發送的 Topic，避免不同模組在同一個 MQTT 連線發送到相同 Topic。存檔中既有的重複只記錄警告，照常運作 |
| `ServiceDefaults` | `DeviceSimulator.ServiceDefaults/Extensions.cs` | 健康檢查與 OpenTelemetry 的共用設定，由 `SimulatorWeb` 引用，部署時也包含在內 |
| `AppHost` | `DeviceSimulator.AppHost/AppHost.cs` | Aspire 啟動專案，只用於本機開發：啟動 `SimulatorWeb` 並提供儀表板；沒有設定已有的 PostgreSQL 或 MQTT Broker 時，自動啟動專用的容器 |

## 模擬流程

### 生產狀態機

```mermaid
stateDiagram-v2
    state "待機<br/>operatingstatus = 0" as Idle
    state "生產中<br/>operatingstatus = 2" as Running
    state "暫停中<br/>operatingstatus = 1" as Paused

    [*] --> Idle: 新增設備
    Idle --> Running: 開始
    Running --> Paused: 暫停
    Paused --> Running: 繼續
    Running --> Idle: 結束（PartCount 歸零）
    Paused --> Idle: 結束（PartCount 歸零）
```

| 狀態 | operatingstatus | PartCount | operatingmode / cycletime |
|---|---|---|---|
| 待機 | 0 準備就緒 | 0 | 固定為最後一次的值 |
| 生產中 | 2 運行中 | 每個發送間隔 +1 | 每次發送隨機 |
| 暫停中 | 1 暫停中 | 保留，不再累加 | 固定為最後一次的值 |

- 發送間隔同時是生產速度：PartCount =「暫停時的基準值 + 開始後經過的完整間隔數」，生產中的發送時間對齊每次 +1 的時間。因為是依時間計算，MQTT 斷線期間也會繼續累加。
- 暫停、重啟或修改間隔時，未滿一個間隔的部分不計；修改間隔時保留已累計的件數，之後用新速度累加。
- runtime 在發送開啟期間累計，operationtime 只在生產中累計，生產結束不歸零；兩者都會存檔，服務停機期間不計。
- currentblock 生產中每秒換一行，暫停時固定，待機時為空字串。
- 警報由使用者觸發，持續到解除為止，與生產狀態互相獨立（警報中仍可繼續生產）；停止發送的設備不可觸發。alarmhistory 照實際 ITRI 設備的格式，保留最近 10 筆警報（實際設備為 50 筆），最舊的在最前面，新警報接在最後面，滿 10 筆時排除最早的；格式細節見 [API](api.md)。
- program 在每次從待機開始生產時更換。program 與警報都會存檔，重啟後維持原值。
- 狀態不允許的操作不做任何事（例如待機時按暫停），API 回傳目前狀態。
- 任何狀態改變都會立即發送一次，讓下游馬上看到。

### 發送開關（模擬關機）

```mermaid
stateDiagram-v2
    state "發送中<br/>依間隔發送" as On
    state "送出離線訊息<br/>IsConnected = false" as Offline
    state "停止發送<br/>不再發送" as Off

    [*] --> On
    On --> Offline: 關閉發送（生產中會先暫停）
    Offline --> Off: 下一次發送時送出一次
    Off --> On: 開啟發送
    Offline --> On: 開啟發送（取消離線訊息）
```

- 關閉：生產中會先暫停（保留 PartCount），送出最後一次 `IsConnected = false` 後停止發送；關閉期間不能開始生產，但可以結束（歸零）。
- 開啟：立即恢復依間隔發送，生產狀態與 PartCount 不變。

### 電流環

| 用電狀態 | 電流 | 累計用電量 |
|---|---|---|
| 運轉 | 依加工循環在待機電流與運轉電流之間變化 | 依功率增加 |
| 待機（新增後的初始狀態） | 待機電流，起伏 ±2% | 依功率增加 |
| 停機 | 0 | 不變，仍持續發送 |

讀值由 `MachineLoad` 依電流環 Id、設定、狀態與時間算出，**不使用隨機數**，相同條件會得到相同結果。這是依 CNC 加工的一般特性建立的模型，不是現場量測資料：

- **電流**：依序為快速定位、主軸加速、粗加工（最大電流）、換刀、主軸加速、精加工、換刀、鑽孔、上下料，之後重複。
- **循環長短與起始位置**：由電流環 Id 決定，每個電流環不同（一次循環約 80～240 秒），所以曲線不會同步；同一個電流環則永遠固定。切換為運轉或重啟服務時，從自己的起始位置開始。
- **功率因數**：隨負載變化，輕載約 0.5、滿載約 0.88。
- **電壓**：凌晨偏高、下午偏低（±1%），負載越重壓降越大；同一時間所有電流環的電網起伏相同。
- 功率 = 電壓 × 電流 × 功率因數。
- 每個電流環在記憶體保留最近 5 分鐘成功發送的讀值，供戰情看板畫電流曲線；不存檔，重啟後重新累積。
- 累計用電量 = 功率對時間的累加，不是隨機值，下游用差值算出的用電會與功率一致。會存檔，服務停機期間不計。
- 反接：功率、功率因數為負值，累計用電量遞減；電流是有效值，仍為正。
- 停止發送是模擬電表斷線：機台仍在用電，恢復後的第一筆會一次反映斷線期間的用電。這種設備沒有離線訊息。
- 電流環與 ITRI 設備互相獨立，不會因為 ITRI 設備開始生產而自動變成運轉。

### PLC

| 狀態 | 點位的值 | 發送 |
|---|---|---|
| RUN（新增後的初始狀態） | 每個發送間隔依變化方式改變一次 | 依間隔發送 |
| STOP | 停在最後的值 | 仍依間隔發送，`running` 為 false |

- **變化方式**：固定、遞增（超出上下限時從另一端重新開始）、隨機（上下限之間，小數取到第 2 位）、切換（true / false 交替）。
- 新增後的第一則訊息是起始值，下一個間隔才開始變化；切換 RUN / STOP、編輯、開啟發送時會立即多發送一次目前的值，不會讓點位多變化一次。
- 停止發送是模擬通訊中斷：RUN 中的點位仍會繼續變化。這種設備沒有離線訊息。
- 位址只是標示，會放進訊息但不影響行為；通用類別不限廠牌，FANUC 會檢查 PMC 位址格式，SIMATIC S7、三菱 MELSEC、歐姆龍 SYSMAC 會檢查各自的位址格式與型別是否相符。只能透過 MQTT 讀取，不提供 PLC 通訊協定（例如 Modbus TCP），下游也無法寫入。
- 數值以 decimal 計算，0.1 之類的小數累加不會有誤差。
- 點位的值會存檔，重啟後從存檔的值繼續，服務停機期間不計。

#### CNC 類別（FANUC、Mazak、SINUMERIK、三菱 M80 / M800）

在 CNC 頁新增時選擇，之後不可變更。程式與存檔和 PLC 共用（`/api/plcs`、資料表 `plcs`），畫面依類別分成 CNC 與 PLC 兩個頁籤。內建一個約 76 秒的加工循環（銑外框 → 鑽 4 孔 → 攻牙 4 孔，每段各換一把刀），「連動」的點位從中取值，所以主軸、進給、座標與狀態訊號互相一致；座標的變化量與進給速度相符。其他變化方式的點位仍各自變化，可以混用。

FANUC 的狀態訊號：

| 加工狀態 | 座標 | 主軸 | OP / STL / SPL | AL | SA、\*ESP |
|---|---|---|---|---|---|
| 加工中（新增後的初始狀態） | 依循環移動 | 旋轉（換刀時停止） | 1 / 1 / 0 | 0 | 1 |
| 進給保持 | 停在目前位置 | 旋轉（換刀時停止） | 1 / 0 / 1 | 0 | 1 |
| 警報 | 停在目前位置 | 停止 | 1 / 0 / 0（加工中發生時） | 1 | 1 |
| 緊急停止 | 停在目前位置 | 停止 | 0 / 0 / 0 | 0 | 0 |
| 待機 | 回到原點 | 停止 | 0 / 0 / 0 | 0 | 1 |

其他廠牌的座標與主軸行為相同。Mazak 範例點位的狀態文字：

| 加工狀態 | `execution` | `estop` | `logic_cond` |
|---|---|---|---|
| 加工中 | ACTIVE | ARMED | NORMAL |
| 進給保持 | FEED_HOLD | ARMED | NORMAL |
| 警報 | STOPPED（加工中發生時，否則為 READY） | ARMED | FAULT |
| 緊急停止 | STOPPED | TRIGGERED | FAULT（3 EMERGENCY STOP） |
| 待機 | READY | ARMED | NORMAL |

SINUMERIK 範例點位的狀態代號：

| 加工狀態 | `progStatus` | `chanStatus` | `chanAlarm` | `textIndex` |
|---|---|---|---|---|
| 加工中 | 3 in progress | 1 active | 0 | 0 |
| 進給保持 | 2 stopped | 2 interrupted | 0 | 0 |
| 警報（加工中發生） | 2 stopped | 2 interrupted | 2 | 警報號碼 |
| 緊急停止（加工中發生） | 2 stopped | 2 interrupted | 2 | 3000 |
| 待機 | 5 aborted | 0 RESET | 0 | 0 |

待機時發生警報或緊急停止，`progStatus` 為 5、`chanStatus` 為 0。

三菱 M80 / M800 範例點位的狀態：

| 加工狀態 | `RunStatus` | OP / STL / SPL | SA |
|---|---|---|---|
| 加工中 | AUT | 1 / 1 / 0 | 1 |
| 進給保持 | HLD | 1 / 0 / 1 | 1 |
| 警報 M01、P33（加工中發生） | BST | 1 / 0 / 0 | 1 |
| 伺服警報 S03 | RDY | 0 / 0 / 0 | 0 |
| 緊急停止 | EMG | 0 / 0 / 0 | 0 |
| 待機 | RDY | 0 / 0 / 0 | 1 |

- 從進給保持恢復時接續原位置；從警報、緊急停止或待機重新加工時循環從頭開始，中斷的那一件不計入件數。
- 切換加工狀態會立即發送一次。它與 RUN / STOP 是分開的：STOP 時循環停住，但切換加工狀態仍會立即反映。
- FANUC：座標、負載、程式名稱等資料在實機是由 CNC 讀取，PMC 沒有固定位址，範例點位的位址留空。`D100`（件數）也只是範例，實機由機台廠決定。
- 加工循環與程式名稱是自訂的範例，不是特定機型的資料；FANUC 不提供 FOCAS 通訊協定。
- 警報的號碼與訊息來源（因機型與版本而異，用於實機前請核對）：
  - FANUC：Series 0i-D 的警報表，取自第三方整理的 [KFAS](https://kfasllc.com/Fanuc-0iD-Alarm-List.htm)，尚未與原廠手冊核對。
  - Mazak：原廠手冊 H740HA0030E（MAZATROL MATRIX，2006 年），較新的 Smooth 系列可能不同。200～399 是各機台的 PLC 警報，內容因機台而異，因此不提供。
  - SINUMERIK：原廠的 840D sl [警報手冊](https://cache.industry.siemens.com/dl/files/189/109801189/att_1077320/v1/840Dsl_alarms_diagnostics_man_0721_en-US.pdf)（07/2021），訊息中的通道、單節與軸名稱為範例值。
  - 三菱：原廠的 M800 / M80 / E80 [警報手冊](https://dl.mitsubishielectric.com/dl/fa/document/manual/cnc/ib1501279/ib1501279engr.pdf)（IB-1501279-R）。`S03 0052` 的訊息由類別與說明組成，畫面實際顯示會再加上軸名稱。
- 不論哪一種警報，座標與主軸都依上表的「警報」處理，不模擬個別警報的停止方式。
- Mazak：範例點位的名稱取自 Mazak 的 MTConnect 示範站，運轉狀態使用 MTConnect 標準的值。**`Xabs` 是機械座標、`Xpos` 是工件座標**，不要依字面判斷。`alarm_number`、`alarm_message` 是自訂名稱。進給 `Fact` 的單位為 mm/min，MTConnect 標準為 mm/s。警報與緊急停止時的 `execution` 尚未與實機核對。只透過 MQTT 發送，不提供 MTConnect Agent（HTTP / XML）。
- SINUMERIK：點位名稱與狀態值取自原廠的 840D sl [NC 變數手冊](https://cache.industry.siemens.com/dl/files/139/109769139/att_991204/v1/840Dsl_ncvar_lists_man_0619_en-US.pdf)（A5E40870419B，06/2019），828D 與 ONE 可能不同。**`actToolEdgeCenterPos` 是工件座標、`actToolBasePos` 是機械座標**，`[1]`～`[3]` 為 X、Y、Z 軸。警報號碼是 `textIndex`；手冊中的 `alarmNo` 是開機後第幾個警報，不是號碼。`alarmText` 是自訂名稱。各狀態對應的代號為依手冊推定，尚未與實機核對。不提供 OPC UA。
- 三菱 M80 / M800：OP、STL、SPL、SA 的定義、第 1 系統的位址（`XC12`、`XC13`、`XC14`、`XC11`）與 `R606`（件數）、`R536`（T 碼）取自原廠的 [PLC 介面手冊](https://dl.mitsubishielectric.com/dl/fa/document/manual/cnc/ib1501272/ib1501272engp.pdf)（IB-1501272-P），運轉狀態文字取自[操作手冊](https://dl.mitsubishielectric.com/dl/fa/document/manual/cnc/ib1501274/ib1501274engp.pdf)（IB-1501274-P）；其餘點位名稱是自訂的。主軸實際轉速的暫存器 `R6506` 存的是 1000 倍的值，與發送的 rpm 不同，因此位址留空。警報與伺服警報時的 `RunStatus` 為依手冊推定，尚未與實機核對。不提供 EZSocket 通訊。

#### SIMATIC S7 類別

和通用類別相同，另外檢查位址格式並帶入 S7 的範例點位。範例點位各自變化，不會互相連動；不提供 S7 通訊協定與 OPC UA。位址格式依據第三方的 [AutomationDirect 位址表](https://cdn.automationdirect.com/static/helpfiles/c-more/cm5/content/635.htm)，尚未與 Siemens 原廠手冊核對。

#### 三菱 MELSEC 與歐姆龍 SYSMAC 類別

做法和 SIMATIC S7 相同，格式見 [api.md](api.md#plc)。不提供 MC Protocol（SLMP）與 FINS。

- MELSEC：字裝置的位元指定與 FX 的八進位 X、Y 依據原廠的 [FX5 程式手冊](https://dl.mitsubishielectric.com/dl/fa/document/manual/plcf/jy997d55801/jy997d55801z.pdf)（JY997D55801）。Q、iQ-R 的裝置代號與十六進位編號依一般用法，尚未逐項與原廠手冊核對。
- SYSMAC：依據原廠的 [CJ2 軟體手冊](https://files.omron.eu/downloads/latest/manual/en/w473_cj2_cpu_units_software_users_manual_en.pdf)（W473）與 [NJ / NX 軟體手冊](https://files.omron.eu/downloads/latest/manual/en/w501_nj_nx-series_cpu_unit_software_users_manual_en.pdf)（W501）。

### 發送排程

以 ITRI 設備為例。電流環的流程相同，由 `EnergyMeterPublishWorker` 與 `EnergyMeterManager` 負責，每次只發送一則訊息，下一次固定排在原本的時間 + 間隔。

```mermaid
sequenceDiagram
    autonumber
    participant W as ItriPublishWorker
    participant DM as DeviceManager
    participant D as Device
    participant BM as MqttBrokerManager
    participant B as MQTT Broker

    loop 每 200ms
        W->>DM: TakeDueMessages(now)
        DM->>D: TakeDueMessage(now)
        alt 到了發送時間
            D-->>DM: ITRI 資料（下一次排在 now + 間隔）
        else 還沒到 / 已停止發送
            D-->>DM: null
        end
        DM-->>W: 本次要發送的設備清單
        alt MQTT 已連線
            W->>BM: PublishAsync × 11 個 Topic
            BM->>B: PUBLISH（QoS 0）
        else 尚未連線
            W->>W: 略過，記錄錯誤
        end
        W->>DM: ReportPublished（成功時間 / 錯誤訊息）
    end
```

1. `ItriPublishWorker` 每 200ms 呼叫 `DeviceManager.TakeDueMessages(now)`。
2. 每台設備自己判斷是否到了發送時間；到了就產生資料，並排定下一次：生產中為下一次 PartCount +1 的時間，其他狀態為「現在 + 間隔」（MQTT 卡住後不會一次補發大量訊息）。
3. Worker 對每台設備發送 11 個 Topic；該設備的 MQTT 連線尚未連上時略過，並記錄錯誤「MQTT「名稱」尚未連線，略過發送」。
4. 發送結果（成功時間或錯誤訊息）回報給設備，顯示在 Web UI 與 API。
5. 一則訊息超過 5 秒送不出去時記為發送逾時，並丟棄該連線重新連線，避免卡住的 Broker 拖住同模組的其他設備與定期存檔。

### 存檔與重啟

```mermaid
flowchart TD
    Op["新增 / 編輯 / 刪除 / 狀態改變"] -- "立即" --> Save
    Tick["發送開啟的設備"] -- "每 30 秒" --> Save
    Stop["正常關閉"] -- "完整寫一次" --> Save
    Save["寫入 PostgreSQL<br/>只更新有改變的欄位"]
    Save -- "失敗" --> Retry["記錄日誌，模擬繼續<br/>下次存檔時補上"]
    Save -. "重啟" .-> Load["還原所有設備與電流環"]
    Load --> Resume["生產中的設備、電流環的用電量<br/>從重啟當下繼續累加"]
```

- 新增、編輯、刪除、狀態改變時立即存檔；發送開啟的設備每 30 秒存一次 PartCount 與累計時間，正常關閉時再完整存一次。電流環的累計用電量與 PLC 點位的值也是每 30 秒存一次（包含停止發送的）。
- 存檔失敗不影響模擬。失敗的新增、修改與刪除會記住，下次存檔時補上，最慢約 30 秒。
- 每台設備各自存檔；同一批中有一筆被資料庫拒絕時，改成逐筆存檔，不影響其他設備。
- ITRI 設備與 CNC 的每次生產會另外記錄開始、暫停、警報、結束與產量，刪除設備後仍保留。規則見 [production-history-design.md](production-history-design.md#怎樣算一次生產)。
- ITRI 的警報紀錄全部保留在資料庫，發送的 alarmhistory 只取最近 10 筆。
- 重啟後還原所有設備；重啟前是生產中的設備，從重啟當下繼續累加（停機期間不計）。電流環維持原本的用電狀態，累計用電量從存檔的值繼續，加工循環與電流曲線重新開始。
- 資料庫中某台 PLC 的內容不正確時，只略過那一台，資料仍保留。
- 第一次啟動的初始資料與 JSON 匯入見 [database-design.md](database-design.md#啟動流程與初始資料)。

## 限制

- **只能單一實例執行**：設備狀態在記憶體中，同時跑多個實例會重複發送、互相覆蓋資料，改用資料庫也不會改變這一點。
- **使用 HTTP，只能在內部網路使用**：密碼與登入 Cookie 在網路上是明文。戰情看板不用登入，連得到網址的人都看得到設備名稱、狀態與產量。見[使用 HTTP 的風險](authentication-design.md#使用-http-的風險)。
- **畫面開著時，停用帳號或改角色最慢 1 分鐘才失效**；API 與重新開啟的頁面立即失效。
- **MQTT 密碼**：設定檔中的預設連線是明文；自行新增的連線在資料庫中已加密，但金鑰（`data/keys`）沒有另外加密，請限制檔案與 volume 的存取權限。從舊版匯入後保留的 `brokers.json.migrated-…` 仍是明文，確認匯入正確後請自行刪除。
- **啟動時必須連得到資料庫**，等待 30 秒仍連不上就停止啟動；執行中斷線則不影響模擬與發送。
- **異常關閉最多遺失約 30 秒的 PartCount、累計時間、累計用電量與 PLC 點位的變化**（正常關閉不會遺失）。
- **設備數據只保留 30 天，一次最多查詢 72 小時**：30 天是建立資料庫時的設定，72 小時是配合 InfluxDB 3 免費版的查詢限制。只記錄有發送的資料，停止發送的期間沒有數據。
- **InfluxDB 中斷時，等待寫入的數據只在記憶體**：最多 5 萬筆，超過會丟棄最舊的；恢復前重啟網站就會遺失。生產紀錄存在 PostgreSQL，不受影響。
- **AI 助理的回答可能有誤**：數字由程式計算並附上資料來源，但模型仍可能選錯查詢或說錯。設備名稱等內容可以影響回答的文字，不會影響查得到的範圍。
- **部分欄位不擬真**：ITRI 的 IsConnected 在發送期間固定為 true，生產中的 cycletime 每次發送都是隨機值，operationtime 依實際生產時間累加，不等於 cycletime 總和；待機 / 暫停時固定的 operatingmode 與 cycletime 不會存檔，重啟後會重新隨機一次。電流環的讀值是模型計算的，不是現場量測資料。
- **QoS 0、不保留訊息（retain = false）**：Broker 或網路異常時訊息可能遺失，新訂閱者要等下一次發送才會收到資料。
- 發送間隔最短 1 秒、最長 3600 秒；每台 ITRI 設備每次發送 11 則訊息、電流環與 PLC 各 1 則，設備數量很多時請留意 Broker 負載。
