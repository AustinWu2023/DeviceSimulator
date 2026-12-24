# 模擬模組：新增、修改與移除

這份文件說明 DeviceSimulator 有哪些模擬模組，以及要新增、修改或移除時該改哪些地方。

## 目前的模組

| | ITRI 設備 | 電流環 | PLC |
|---|---|---|---|
| 模擬對象 | 工研院 CNC 模組 | Finder 電表 | 自訂點位的 PLC，不限廠牌；另有 SIMATIC S7、三菱 MELSEC、歐姆龍 SYSMAC，以及 CNC 類別 FANUC、Mazak、SINUMERIK、三菱 M80 / M800 |
| 專案資料夾 | `ItriCncSimulator/` | `EnergyMeterSimulator/` | `PlcSimulator/` |
| 註冊方法 | `AddItriCncSimulator()` | `AddEnergyMeterSimulator()` | `AddPlcSimulator()` |
| 業務規則 | `Simulation/Device.cs` | `Simulation/EnergyMeter.cs`、`Simulation/MachineLoad.cs` | `Simulation/Plc.cs`、`Simulation/PlcTagRules.cs`、`Simulation/CncMachine.cs`、`Simulation/CncProfile.cs` |
| 管理頁 | `/itri-devices`（`ItriDevices.razor`） | `/power-analyzers`（`EnergyMeters.razor`，舊網址 `/current-loops` 會轉址） | `/plcs`（`Plcs.razor`）、`/cncs`（`Cncs.razor`），共用 `Shared/PlcListView.razor` |
| API | `/api/devices` | `/api/power-analyzers`（舊網址 `/api/current-loops` 由 `Program.cs` 改寫過來） | `/api/plcs` |
| MQTT 訊息 | 每次 11 個 Topic | 每次一則 JSON | 每次一則 JSON |
| 資料表 | `itri_devices`、`itri_alarm_logs` | `energy_meters` | `plcs`、`plc_tags`、`cnc_states` |
| 生產紀錄 | 有 | 沒有 | 只有 CNC 類別 |
| 設備數據（InfluxDB，選用） | `itri_telemetry` | `energy_telemetry` | `plc_telemetry`，每個點位各一筆 |
| 測試 | `tests/ItriCncSimulator.Tests` | `tests/EnergyMeterSimulator.Tests` | `tests/PlcSimulator.Tests` |

電流環在程式內部稱為 `EnergyMeter`，對外的 API 與設定沿用 `CurrentLoop`（原因見 [architecture.md](architecture.md)）。

各模組**互不相依**，只共用 `MqttBrokerManagement`（MQTT 連線與存檔介面）；存檔由 `DeviceSimulator.Persistence` 實作，再由 `SimulatorWeb` 組合成同一個網站：

![模組關係：SimulatorWeb 註冊並操作 ItriCncSimulator、EnergyMeterSimulator 與 PlcSimulator，三者都透過共用的 MqttBrokerManagement 發送到 MQTT Broker；新模組以相同方式接上](images/modules.png)

## 我要改哪裡

| 想做的事 | 改哪裡 |
|---|---|
| 多一台設備、電流環、CNC 或 PLC，或調整 PLC 的點位 | **不用改程式**，在網頁上新增 |
| 暫時不要某台設備的資料 | **不用改程式**，在網頁上關閉「發送」 |
| 新增或修改 ITRI 的警報種類 | `ItriCncSimulator/Models/AlarmType.cs` 的 `All`，畫面會自動列出；另外更新 `DeviceContracts.cs` 的欄位說明與 [api.md](api.md) |
| 新增 ITRI 的 MQTT 欄位 | `Models/ITRI/Controller.cs`、`Device.BuildPayload`、`TopicMessageBuilder` |
| 調整電流環的加工循環、功率因數、電壓 | `EnergyMeterSimulator/Simulation/MachineLoad.cs` |
| 新增電流環的 MQTT 欄位 | `Models/FinderPayload.cs`、`EnergyMeter.TakeDueMessage` |
| 新增 PLC 廠牌，或調整 S7、MELSEC、SYSMAC 的位址格式、範例點位 | `PlcSimulator/Simulation/PlcTagRules.cs`（位址格式）、`PlcManager.cs` 的 `S7Tags`、`MelsecTags`、`SysmacTags`（範例點位）；新增廠牌時另外修改 `Models/Cnc.cs` 的 `PlcCategory`，以及 `StatusDisplay.cs`、`PlcListView.razor` 的文字 |
| 新增 PLC 點位的型別或變化方式 | `Models/PlcTag.cs`、`Simulation/PlcTagRules.cs`，以及 `StatusDisplay.cs` 的文字 |
| 新增 CNC 廠牌，或調整現有廠牌的狀態文字、警報、範例點位 | `PlcSimulator/Simulation/CncProfile.cs`、`Models/Cnc.cs` 的 `PlcCategory`，以及 `StatusDisplay.cs`、`PlcListView.razor` 的文字 |
| 調整 CNC 的加工循環，或新增可連動的資料 | `PlcSimulator/Simulation/CncMachine.cs`、`Models/Cnc.cs` 的 `CncSignal`，以及 `StatusDisplay.cs` 的文字與 [api.md](api.md) |
| 新增一種設備（例如磅秤、沖壓機） | [新增模組](#新增模組) |
| 不再需要某一種設備 | [移除模組](#移除模組) |

## 新增模組

以新增「磅秤」為例，專案名稱假設為 `ScaleSimulator`。**建議複製 `EnergyMeterSimulator` 來改**，它的結構最簡單。

### 1. 建立模組專案

| 檔案 | 內容 | 參考 |
|---|---|---|
| `ScaleSimulator.csproj` | 類別庫，只參考 `MqttBrokerManagement` | `EnergyMeterSimulator.csproj` |
| `Models/` | MQTT 訊息格式、存檔格式 | `FinderPayload.cs`、`EnergyMeterDefinition.cs` |
| `Options/` | 預設發送間隔 | `EnergyMeterOptions.cs` |
| `Simulation/Scale.cs` | 設備實體：狀態、讀值、發送排程、設定驗證；實作 `ISource`，設定實作 `ISourceSettings` | `EnergyMeter.cs` |
| `Simulation/ScaleManager.cs` | 協調者：繼承共用的 `SourceManager`（加鎖、增刪改、Topic 不可重複、定期存檔），只需提供驗證、快照、存檔方式與自己的操作 | `EnergyMeterManager.cs` |
| `ScalePublishWorker.cs` | 背景發送：繼承共用的 `PublishWorker`，只需提供資料來源 | `EnergyMeterPublishWorker.cs` |
| `ServiceCollectionExtensions.cs` | `AddScaleSimulator()` | 同名檔案 |

- 業務規則寫在實體，不要寫在 Manager 或頁面。
- 發送間隔與 Topic 的規則用共用的 `PublishInterval`、`TopicPath`，不要重寫。
- 頁面繼承 `LivePageBase`，就會每秒自動更新。
- 沒有註冊 `IBrokerUsage` 時，使用中的 MQTT 連線會被誤刪。
- 發送次數與耗時的指標由 `PublishWorker` 自動回報，以 `ModuleName` 區分模組，不用另外處理。啟用後再改名稱，既有的圖表會對不上，見 [operations.md](operations.md#指標)。
- 要記錄每次發送的數值時，在發送工作（例：`EnergyMeterPublishJob`）覆寫 `GetTelemetry`，在 `TelemetryTables` 加上資料表名稱，並在 `TelemetryMetric` 列出可以畫圖的欄位；數據趨勢頁的清單也要加上新設備。欄位的型別決定後不能再改。
- 設備有「一次生產」的概念時，參考 `DeviceManager` 覆寫 `ProductionOf` 並建立 `ProductionRecorder`，就會自動留下生產紀錄；同時在 `ProductionSourceType` 加上新的種類。
- Manager 的建構式要用 `Restore` 還原存檔的設備，才會登記 Topic；一次發送多個 Topic 時要覆寫 `TopicsOf`，否則無法發現與其他模組重複的 Topic。

### 2. 加入方案

```bash
dotnet sln DeviceSimulator.sln add ScaleSimulator/ScaleSimulator.csproj tests/ScaleSimulator.Tests/ScaleSimulator.Tests.csproj
dotnet add SimulatorWeb/SimulatorWeb.csproj reference ScaleSimulator/ScaleSimulator.csproj
```

`Dockerfile` 也要在還原步驟加一行，讓套件還原可以使用快取（漏掉仍能建置，但每次會比較慢）：

```dockerfile
COPY ./ScaleSimulator/ScaleSimulator.csproj ./ScaleSimulator/
```

Aspire（`DeviceSimulator.AppHost`）啟動的是整個 `SimulatorWeb`，新增或移除模組都不用修改。

### 3. 接上資料庫（`DeviceSimulator.Persistence/`）

| 檔案 | 要加什麼 | 參考 |
|---|---|---|
| `Entities/ScaleEntity.cs` | 繼承 `SourceEntity`，只加自己的欄位；屬性不開放外部修改 | `EnergyMeterEntity.cs` |
| `Configurations/ScaleConfiguration.cs` | 繼承 `SourceConfiguration` | `EnergyMeterConfiguration.cs` |
| `SimulatorDbContext.cs` | `DbSet` | |
| `Stores/Stores.cs` | `ScaleStore` | `EnergyMeterStore` |
| `ServiceCollectionExtensions.cs` | 註冊 `IDefinitionStore<ScaleDefinition>` | |
| `Seeding/DemoData.cs`、`DatabaseInitializer.cs` | 範例設備（可省略）；`HasDataAsync` 要加上新的資料表 | |

最後產生 Migration，做法見 [development.md](development.md#修改時的注意事項)。

### 4. 接上網站（`SimulatorWeb/`）

| 檔案 | 要加什麼 |
|---|---|
| `Program.cs` | 呼叫 `AddScaleSimulator()`，並更新 Swagger 說明文字 |
| `Components/_Imports.razor` | 新模組的 `@using` |
| `Components/Pages/Scales.razor` | 管理頁 |
| `Components/Layout/TopNav.razor` | 選單項目，放在「設備」分組 |
| `Components/Pages/Dashboard.razor` | 頁籤、KPI 與卡片。依 `Tab` 的值判斷（參考 `ShowPlcs`），並更新 `ShowItri` |
| `Endpoints/Scales/` | REST API，用自己的 `Group` |
| `Endpoints/StatusEndpoint.cs` | 設備總數 |
| `Assistant/StatusQueries.cs` | AI 助理查詢設備狀態：`DeviceKind` 與轉成共同格式的 `From` 方法 |
| `Components/Shared/StatusDisplay.cs` | 狀態的文字與圖示 |
| `wwwroot/app.css` | 需要時才加樣式 |
| MQTT 連線使用中的提示 | 文字寫的是「設備、電流環、CNC 或 PLC」，要加上新的種類：`Components/Pages/MqttBrokers.razor`、`Endpoints/Brokers/BrokerEndpoints.cs`，以及 `MqttBrokerManagement/MqttBrokerManager.cs`（`BrokerTests.cs`、`BrokerApiTests.cs` 會檢查這段文字） |

### 5. 測試與文件

- 新增 `tests/ScaleSimulator.Tests`，至少涵蓋設定驗證、狀態切換、發送排程、存檔還原。可參考 `EnergyMeterManagerTests.cs`，共用工具在 `tests/Shared`。
- 在 `tests/DeviceSimulator.Persistence.Tests` 的 `Every_field_survives_a_restart` 加上新的設備。
- 在 `tests/SimulatorWeb.Tests` 新增 API 測試，並把新網址加到 `ApiContractTests.cs`。
- 更新[文件清單](#要一起更新的文件)。

## 移除模組

> **先確認沒有人在用。** 移除後該模組的頁面、API 與 MQTT 訊息都會消失，依賴這些資料的下游測試會收不到資料。
>
> 只是暫時不用時，關閉「發送」即可，不需要移除。也不要只拿掉 `Program.cs` 的註冊，**服務會無法啟動**（其他頁面與 API 仍需要它）。

### 共同步驟

1. 從方案與網站移除，再刪除資料夾（以電流環為例）：

   ```bash
   dotnet sln DeviceSimulator.sln remove EnergyMeterSimulator/EnergyMeterSimulator.csproj tests/EnergyMeterSimulator.Tests/EnergyMeterSimulator.Tests.csproj
   dotnet remove SimulatorWeb/SimulatorWeb.csproj reference EnergyMeterSimulator/EnergyMeterSimulator.csproj
   git rm -r EnergyMeterSimulator tests/EnergyMeterSimulator.Tests
   ```

2. 依下面的清單修改 `SimulatorWeb/` 與 `Dockerfile`。
3. MQTT 連線使用中的提示寫的是「設備、電流環、CNC 或 PLC」，一併修改（檔案見[接上網站](#4-接上網站simulatorweb)）。
4. 生產紀錄（`production_runs`）是共用的，移除 ITRI 或 PLC 模組後，舊紀錄仍可查詢，不需要刪除。`ProductionSourceType` 的名稱也要保留，否則舊紀錄無法讀取。
5. 移除 `DeviceSimulator.Persistence` 中該模組的 Entity、設定、Store、匯入與範例資料，並產生 Migration。**這會刪除資料表與裡面的資料**，部署前先備份。
6. 移除 `TelemetryTables` 與 `TelemetryMetric` 中該設備的項目（PLC 只有前者與 `tag:` 的處理）。InfluxDB 中的舊數據不用處理，最多 30 天後會自動刪除。
7. 建置。漏改的程式碼會出現編譯錯誤，照著錯誤訊息補完即可。
8. 更新[文件清單](#要一起更新的文件)。

### 移除電流環

| 檔案 | 要移除什麼 |
|---|---|
| `Dockerfile` | `EnergyMeterSimulator` 的 `COPY` |
| `SimulatorWeb/Program.cs` | `using EnergyMeterSimulator`、`AddEnergyMeterSimulator()`、Swagger 說明文字 |
| `Assistant/StatusQueries.cs` | `EnergyMeterManager` 注入、`DeviceKind` 的 `PowerAnalyzer` 與對應的 `From` 方法 |
| `Components/_Imports.razor` | 三行 `EnergyMeterSimulator.*` |
| `Components/Layout/TopNav.razor` | 「電流環」選單 |
| `Components/Pages/EnergyMeters.razor` | 整個檔案 |
| `Components/Shared/CurrentChart.razor` | 整個檔案（電流曲線） |
| `Components/Pages/Dashboard.razor` | `EnergyMeterManager` 注入、頁籤、`else` 的電流環區塊、`_meter` 與 `Meter` 開頭的欄位與方法 |
| `Components/Pages/Telemetry.razor` | `EnergyMeterManager` 注入，以及設備清單中的電流環 |
| `Components/Shared/StatusDisplay.cs` | `LoadState` 的方法 |
| `Endpoints/CurrentLoops/` | 整個資料夾 |
| `tests/SimulatorWeb.Tests/` | `CurrentLoopApiTests.cs`，以及其他檔案中用到 `power-analyzers` 的部分 |
| `Endpoints/StatusEndpoint.cs` | `EnergyMeterManager` 與 `CurrentLoopCount` |
| `tests/DeviceSimulator.Telemetry.Tests` | 專案參考，以及用到 `EnergyMeterPublishJob` 的測試（多個測試用它產生資料，要改用其他設備） |
| `wwwroot/app.css`、`app.js` | 「電流曲線」與「電流環」的樣式、讀值提示（不移除也不影響執行） |

### 移除 PLC

| 檔案 | 要移除什麼 |
|---|---|
| `Dockerfile` | `PlcSimulator` 的 `COPY` |
| `SimulatorWeb/Program.cs` | `using PlcSimulator`、`AddPlcSimulator()`、Swagger 說明文字 |
| `Assistant/StatusQueries.cs` | `PlcManager` 注入、`DeviceKind` 的 `Cnc`、`Plc` 與對應的 `From` 方法 |
| `Components/_Imports.razor` | 三行 `PlcSimulator.*` |
| `Components/Layout/TopNav.razor` | 「PLC」與「CNC」選單 |
| `Components/Pages/Plcs.razor`、`Components/Pages/Cncs.razor`、`Components/Shared/PlcListView.razor` | 整個檔案 |
| `Components/Pages/Dashboard.razor` | `PlcManager` 注入、頁籤、`ShowPlcs`、`ShowCncs` 的區塊、`_plc` 開頭的欄位與 `_cncs` |
| `Components/Pages/Telemetry.razor` | `PlcManager` 注入，以及設備清單中的 PLC 與 CNC |
| `Components/Shared/StatusDisplay.cs` | `Plc` 開頭的方法，以及 `PlcTagMode`、`PlcCategory`、`CncState`、`CncSignal` 的方法 |
| `Endpoints/Plcs/` | 整個資料夾 |
| `Endpoints/StatusEndpoint.cs` | `PlcManager` 與 `PlcCount` |
| `tests/SimulatorWeb.Tests/` | `PlcApiTests.cs`，以及其他檔案中用到 `plcs` 的部分 |
| `tests/DeviceSimulator.Telemetry.Tests` | 專案參考，以及用到 `PlcPublishJob` 的測試 |
| `wwwroot/app.css` | 「PLC 點位編輯」與 `.cnc-state` 的樣式（不移除也不影響執行） |

### 移除 ITRI 設備

戰情看板首頁預設是 ITRI CNC 頁籤，要先改成預設顯示其他模組。

| 檔案 | 要移除什麼 |
|---|---|
| `Dockerfile` | `ItriCncSimulator` 的 `COPY` |
| `SimulatorWeb/Program.cs` | `using ItriCncSimulator`、`AddItriCncSimulator()`、Swagger 說明文字 |
| `Assistant/StatusQueries.cs` | `DeviceManager` 注入、`DeviceKind` 的 `Itri` 與對應的 `From` 方法 |
| `Components/_Imports.razor` | 四行 `ItriCncSimulator.*` |
| `Components/Layout/TopNav.razor` | 「ITRI CNC」選單 |
| `Components/Pages/ItriDevices.razor` | 整個檔案 |
| `Components/Pages/Dashboard.razor` | `DeviceManager` 注入、頁籤、ITRI 區塊與狀態篩選、相關欄位與方法 |
| `Components/Pages/Telemetry.razor` | `DeviceManager` 注入，以及設備清單中的 ITRI |
| `Components/Shared/DeviceStatusFilter.cs` | 整個檔案 |
| `Components/Shared/StatusDisplay.cs` | `ProductionState` 的方法 |
| `Endpoints/Devices/` | 整個資料夾 |
| `tests/SimulatorWeb.Tests/` | `DeviceApiTests.cs`，以及其他檔案中用到 `devices` 的部分（包含 `ProductionRunApiTests.cs`、`TelemetryApiTests.cs`，要改用其他設備測試） |
| `tests/DeviceSimulator.Telemetry.Tests` | 專案參考，以及用到 `ItriPublishJob` 的測試 |
| `Endpoints/StatusEndpoint.cs` | `DeviceManager`、`WorkerOptions`，以及 `DefaultIntervalSeconds`、`DeviceCount`、`RunningCount` |
| `appsettings*.json`、`envs/*.env` | `Worker`、`WORKER__INTERVALMS`（不移除也不影響執行） |

`StatusEndpoint` 的欄位移除後，`/api/status` 的回應會改變，請先通知使用這個 API 的人。

## 完成後的檢查

```bash
dotnet test DeviceSimulator.sln
docker build -t mockcncserver:dev .
```

兩個都成功後，**用本機的 MQTT Broker**（見 [development.md](development.md#使用-aspire-執行建議)）啟動並確認：

- 選單與戰情看板的頁籤正確，每個頁面都能開啟。
- 登入後，`/swagger` 的 API 清單正確，`/api/status` 有回應。
- 新增模組時：能新增設備、收到 MQTT 訊息；重啟後設備還在；使用中的 MQTT 連線不能刪除。
- 移除模組時：其他模組的設備與發送不受影響。

### 要一起更新的文件

| 文件 | 內容 |
|---|---|
| 本文件 | 目前的模組、要修改的檔案、模組關係圖（[更新方式](development.md#更新架構圖)） |
| [README.md](../README.md) | 簡介與功能列表 |
| [architecture.md](architecture.md) | 架構圖、元件表、模擬流程 |
| [database-design.md](database-design.md) | ER 圖、資料表說明、範例設備 |
| [production-history-design.md](production-history-design.md) | 生產紀錄的規則、設備數據的欄位 |
| [api.md](api.md) | REST API 與 MQTT 訊息格式 |
| [operations.md](operations.md) | 設定、日常操作、故障處理 |
| [development.md](development.md) | 測試範圍、專案結構 |
| [demo.md](demo.md) | 頁面清單；選單或看板有變動時重錄 GIF |
| [deploy.md](deploy.md) | 給 AI 的規則、更新後的確認步驟 |
