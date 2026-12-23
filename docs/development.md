# 本機開發與測試

## 環境需求

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。裝了多個版本時，先用 `dotnet --version` 確認是 10.x
- 使用 Aspire 時需要 Docker；不使用時需要一個可連線的 MQTT Broker

## 使用 Aspire 執行（建議）

先啟動 Docker，再於專案根目錄執行：

```bash
dotnet run --project DeviceSimulator.AppHost
```

會一次啟動專用的 MQTT Broker 與 SimulatorWeb，不需要自己起 Broker。console 會顯示 Aspire 儀表板的登入網址，可以看各服務的狀態、日誌、指標與追蹤。按 `Ctrl+C` 全部停止。

| 項目 | 位置 |
|---|---|
| SimulatorWeb | `http://localhost:9201` |
| MQTT Broker | `localhost:1884`（允許匿名連線） |

- 訂閱訊息（不需安裝 mosquitto）：`docker exec $(docker ps -qf 'name=^mqtt-[a-z]{8}$') mosquitto_sub -t '#' -v`
- 預設 MQTT 連線固定指向這個 Broker：主機、port、帳號、密碼與 TLS 由 AppHost 指定，不受環境變數影響；其他設定（例如 `MQTT__BASETOPICPREFIX`）照常生效。
- 設備存檔與直接執行時相同，都在 `SimulatorWeb/data/`。**在網頁上自行新增的 MQTT 連線也會照常連線與發送**，不會改成本機 Broker。
- 不要和直接執行同時使用：兩者共用同一份存檔，會互相覆蓋（見[限制](architecture.md#限制)）。
- 啟動的服務、port 與 Broker 設定在 `DeviceSimulator.AppHost/`（`AppHost.cs`、`mosquitto.conf`）。
- Aspire 只用於本機開發，部署仍使用 Docker Compose（見 [deploy.md](deploy.md)）。

## 直接執行（不使用 Aspire）

本機測試建議自己起一個 Broker，避免把測試資料送到共用的 dev Broker：

```bash
# 本機起一個 MQTT Broker（允許匿名連線）
docker run -d --name mosquitto -p 1883:1883 eclipse-mosquitto:2 \
  sh -c 'printf "listener 1883\nallow_anonymous true\n" > /tmp/m.conf && mosquitto -c /tmp/m.conf'
```

```bash
cd SimulatorWeb
# 指向本機 Broker（appsettings 預設就是 localhost）
export MQTT__HOST=localhost MQTT__USERNAME= MQTT__PASSWORD=
dotnet run
```

- 網址看 console 顯示的 `Now listening on: http://localhost:xxxx`。
- 設備存檔在 `SimulatorWeb/data/`（已加入 `.gitignore`），刪掉這個資料夾即可從空白開始。
- 訂閱看實際發送的訊息：

```bash
docker exec mosquitto mosquitto_sub -t '#' -v
```

### 沒有安裝 .NET 10 SDK 時

可以用 SDK 容器建置與測試（不會在專案內產生 bin / obj）：

```bash
docker run --rm -v "$PWD":/repo:ro mcr.microsoft.com/dotnet/sdk:10.0-noble sh -c \
  'cp -r /repo /src && cd /src && rm -rf */bin */obj tests/*/bin tests/*/obj && dotnet test DeviceSimulator.sln'
```

## 單元測試

```bash
dotnet test DeviceSimulator.sln
```

- 測試專案：`tests/ItriCncSimulator.Tests`、`tests/EnergyMeterSimulator.Tests`、`tests/PlcSimulator.Tests`、`tests/MqttBrokerManagement.Tests`、`tests/SimulatorWeb.Tests`（xUnit），共用的測試工具在 `tests/Shared`。
- 測試不需要網路，也不會連到任何 MQTT Broker：`SimulatorWeb.Tests` 會啟動真正的網站，但移除背景發送並使用暫存資料夾。
- 業務規則集中在實體（充血模型）：ITRI 設備為 `ItriCncSimulator/Simulation/Device.cs`，電流環為 `EnergyMeterSimulator/Simulation/EnergyMeter.cs`，PLC 為 `PlcSimulator/Simulation/Plc.cs`、`PlcTagRules.cs` 與 `CncMachine.cs`。測試直接建立實體並傳入時間，不需要 MQTT、檔案或等待真實時間。
- ITRI 設備的涵蓋範圍：
  - 建立與驗證（名稱、前綴、間隔的規則與錯誤訊息）
  - 生產狀態機（開始、暫停、繼續、結束，以及不允許的操作）
  - PartCount 依發送間隔累加
  - 發送排程（依間隔發送、狀態改變立即發送、長時間卡住後不會補發）
  - 發送開關（停止時暫停並送一次離線訊息、停止期間不能開始、重新開啟）
  - 待機 / 暫停時固定 operatingmode 與 cycletime
  - 警報（觸發、持續、換成其他警報、解除、不影響生產、訊息格式，且不會自行發生）
  - 存檔與還原（重啟後從重啟當下繼續累加、舊版存檔相容）
  - 編輯設定與發送結果記錄
- 各個 Manager 的涵蓋範圍：自動命名、Topic 不可重複、存檔時機、存檔失敗仍可運作、重啟還原、使用中的 MQTT 連線不能刪除、同時新增。
- 網站的涵蓋範圍：
  - `ApiContractTests` 固定 API 網址與回應欄位；失敗代表既有的呼叫端會壞掉，確定要變更時再一起修改測試與 [api.md](api.md)
  - 各 API 的成功、400、404 與重啟後資料還在，以及每個頁面都能開啟
  - 不含網頁上的按鈕操作，修改頁面後仍要用瀏覽器確認
- 共用部分的涵蓋範圍：
  - MQTT 連線的驗證、密碼保留規則、名稱重複與刪除限制
  - 發送間隔與 Topic 的規則
  - 背景發送、斷線重連、Client Id 前綴（使用測試程式內的 MQTT Broker，不需另外啟動）
- 電流環的涵蓋範圍：
  - 設定驗證與 MQTT 訊息格式
  - 讀值範圍、加工循環、每個電流環節奏不同且固定
  - 累計用電量等於功率對時間的累加、反接時遞減
  - 發送排程、停止發送期間仍累計用電
  - 存檔與還原、最近 5 分鐘的讀值
- PLC 的涵蓋範圍：
  - PLC 與點位的設定驗證、MQTT 訊息格式
  - 固定、遞增、隨機、切換的變化與上下限
  - RUN / STOP、停止發送、發送排程
  - CNC 類別：FANUC 的 PMC 位址格式、Mazak 的 MTConnect 名稱與狀態文字、SINUMERIK 的狀態代號、三菱的狀態訊號、加工循環、各加工狀態的連動訊號、選擇與更換警報、存檔與還原
  - S7、MELSEC、SYSMAC 位址格式與型別是否相符、CNC 與 PLC 分頁顯示
  - 編輯與重啟後保留點位的值、存檔中有壞資料時只略過該台

## CI

`.github/workflows/ci.yml` 會在 push 到 `main`、`dev` 以及開 PR 時執行，也可以在 GitHub 的 Actions 頁面手動執行：

- 建置與測試：以 Release 建置整個方案並執行所有測試，測試結果與涵蓋率可在該次執行的 Artifacts 下載（保留 7 天）
- 建置 Docker 映像：只確認能建置，不會推送

## 專案結構

```
DeviceSimulator/                # 專案根目錄（Makefile / Dockerfile / compose）
├─ Dockerfile
├─ Makefile
├─ docker-compose.yml           # 基底，共用設定（volume）
├─ docker-compose.dev.yml       # dev 覆蓋（port 9200、dev.env）
├─ SimulatorWeb/                # 啟動專案：Web UI、REST API
│  ├─ envs/                     # 環境變數（dev.env）
│  ├─ appsettings*.json
│  ├─ Program.cs                # 註冊各模組、Blazor、FastEndpoints、Swagger
│  ├─ Components/               # Blazor Web UI（Pages、Layout、Shared）
│  ├─ Endpoints/                # FastEndpoints REST API
│  └─ wwwroot/                  # CSS、JS
├─ DeviceSimulator.AppHost/     # Aspire：本機開發時一次啟動 MQTT Broker 與 SimulatorWeb
├─ DeviceSimulator.ServiceDefaults/  # OpenTelemetry 與健康檢查的共用設定
├─ ItriCncSimulator/            # 類別庫：工研院 CNC 模擬
│  ├─ ServiceCollectionExtensions.cs  # AddItriCncSimulator()
│  ├─ ItriPublishWorker.cs      # 背景發送（共用流程在 MqttBrokerManagement/PublishWorker.cs）
│  ├─ Simulation/               # Device（設備實體）、DeviceManager（協調者）、假資料產生
│  ├─ Infrastructure/MqttMessageBuilder/  # ITRI 資料 → MQTT Topic 訊息
│  ├─ Models/                   # ITRI 資料模型、存檔格式
│  ├─ Options/                  # 設定類別
│  └─ Persistence/              # 設備的 JSON 存檔
├─ EnergyMeterSimulator/        # 類別庫：電流環（Finder 電表）模擬，結構與 ItriCncSimulator 相同
├─ PlcSimulator/                # 類別庫：PLC 模擬（自訂點位，含 FANUC、Mazak、SINUMERIK、三菱、SIMATIC S7、歐姆龍），結構與 EnergyMeterSimulator 相同
├─ MqttBrokerManagement/        # 類別庫：多 MQTT 連線管理、存檔、背景發送流程、Topic 與間隔規則，各模組共用
├─ tests/                       # 測試（每個專案各一個測試專案，共用工具在 Shared/）
├─ docs/                        # 文件、圖片（images/）與架構圖原始檔（diagrams/）
└─ DeviceSimulator.sln
```

## 更新架構圖

[architecture.md](architecture.md) 的整體架構圖與 [modules.md](modules.md) 的模組關係圖是用 [Archify](https://github.com/tt-a1i/archify) 產生的圖片，不能直接在 md 修改。其他流程圖是 Mermaid，直接改文字即可。

| 圖片 | 原始檔 |
|---|---|
| `docs/images/architecture.png` | `docs/diagrams/architecture.json` |
| `docs/images/modules.png` | `docs/diagrams/modules.json` |

1. 安裝 Archify（需要 Node.js 18 以上與 Chrome，只需一次）：

   ```bash
   npx skills add tt-a1i/archify -g
   ```

2. 修改原始檔，或請 Claude Code 使用 Archify 修改。
3. 在專案根目錄產生網頁（模組關係圖把兩處 `architecture.json`、`architecture.html` 換成 `modules`）。安裝位置不同時，請調整路徑：

   ```bash
   node ~/.claude/skills/archify/bin/archify.mjs finalize architecture \
     docs/diagrams/architecture.json .archify/architecture.html --quality showcase
   ```

4. 用瀏覽器開啟 `.archify/architecture.html`，切換成淺色，從匯出選單選 PNG，覆蓋 `docs/images/` 內的同名圖片。
5. 原始檔與圖片一起 commit。`.archify/` 是暫存檔，不會進版控。

## 修改時的注意事項

- **設備行為**（狀態、PartCount、發送內容）改在 `Device`，並補上對應的單元測試；`DeviceManager` 只處理存檔與對外的操作，鎖與跨設備規則在共用的 `SourceManager`，修改會影響所有模組。
- **MQTT 連線的設定規則**改在 `Broker`；`MqttBrokerManager` 只處理鎖、存檔、實際連線與跨連線規則。
- **新增警報種類**：CNC 修改 `PlcSimulator/Simulation/CncProfile.cs` 的 `Alarms`，畫面會自動列出，並更新 [api.md](api.md)；ITRI 修改 `ItriCncSimulator/Models/AlarmType.cs` 的 `All`，並更新 `DeviceContracts.cs` 的欄位說明與 [api.md](api.md)。
- **新增 ITRI 的 MQTT 欄位**：修改 `ItriCncSimulator/Models/ITRI/Controller.cs`、`Device.BuildPayload` 與 `TopicMessageBuilder`，並更新 [api.md](api.md) 的訊息格式。
- **新增或移除模擬模組**：步驟與要修改的檔案見 [modules.md](modules.md)。
- **新增 API**：在 `SimulatorWeb/Endpoints/` 新增 Endpoint 並設定 `Group<DevicesGroup>()`、`Group<CurrentLoopsGroup>()`、`Group<PlcsGroup>()` 或 `Group<BrokersGroup>()`，Swagger 會自動列出。
- **存檔格式**：`DeviceDefinition`、`EnergyMeterDefinition`、`PlcDefinition`、`PlcTag` 新增欄位時要給預設值，讓舊的存檔仍能讀取。
- **YamlDotNet** 固定為 18.1.2：`FastEndpoints.Swagger` 與 Aspire 間接使用的版本有弱點（[GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h)）。`SimulatorWeb.csproj` 與 `DeviceSimulator.AppHost.csproj` 各有一行，上游改用 18.1.2 以上後即可移除。用 `dotnet list DeviceSimulator.sln package --vulnerable --include-transitive` 檢查。
- MQTTnet 維持 4.x：5.x 有破壞性變更，升級需另外調整 `MqttBrokerConnection`。
