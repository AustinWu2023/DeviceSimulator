# 本機開發與測試

## 環境需求

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。裝了多個版本時，先用 `dotnet --version` 確認是 10.x
- Docker：Aspire 與資料庫相關的測試都會用到
- 不使用 Aspire 時，需要自己準備 PostgreSQL（15 以上）與 MQTT Broker

## 使用 Aspire 執行（建議）

先啟動 Docker，再於專案根目錄執行：

```bash
dotnet run --project DeviceSimulator.AppHost
```

會啟動 SimulatorWeb；PostgreSQL 與 MQTT Broker 沒有設定時會自動啟動專用的容器，不需要自己準備。第一次啟動會建立 6 台範例設備，用 `admin`、密碼 `1234` 登入，開啟「發送」後才會送出資料。console 會顯示 Aspire 儀表板的登入網址，可以看各服務的狀態、日誌、指標與追蹤。按 `Ctrl+C` 全部停止。

| 項目 | 位置 |
|---|---|
| SimulatorWeb | `http://localhost:9201` |
| MQTT Broker | `localhost:1884`（允許匿名連線），或設定的 Broker |
| PostgreSQL | port 每次不同，連線字串可在儀表板查看；或設定的資料庫 |

### 使用本機已有的 PostgreSQL 與 MQTT Broker

已經有共用的服務時，設定一次就不會再啟動專用的容器。兩項各自獨立，可以只設定其中一項：

```bash
dotnet user-secrets set "ConnectionStrings:DeviceSimulator" \
  "Host=localhost;Port=5432;Database=device_simulator;Username=device_simulator;Password=<密碼>" --project DeviceSimulator.AppHost
dotnet user-secrets set "AppHost:MqttHost" "localhost" --project DeviceSimulator.AppHost
```

要記錄設備數據時，再設定 InfluxDB 3（選用，沒有設定時不會自動啟動容器）：

```bash
dotnet user-secrets set "Telemetry:Influx:Url" "http://localhost:8181" --project DeviceSimulator.AppHost
dotnet user-secrets set "Telemetry:Influx:Token" "<token>" --project DeviceSimulator.AppHost
```

要使用 AI 助理時，再設定 Ollama，見[使用 AI 助理](#使用-ai-助理)。

- port 不是 1883 時，再設定 `AppHost:MqttPort`。只支援免帳密的 Broker；其他 Broker 請在網頁上新增連線。
- AppHost 與 SimulatorWeb 共用同一份 user secrets，連線字串在任一個專案設定都有效。
- 要改回專用的容器，用 `dotnet user-secrets remove "<名稱>" --project DeviceSimulator.AppHost` 移除設定。
- 修改或移除設定後，重新啟動 AppHost 就會生效。
- 儀表板會列出 `postgres`、`mqtt`，以及有設定時的 `influxdb`、`ollama`，並定期檢查連線，連不上時顯示不正常（Unhealthy）。AppHost 不會啟動或停止它們，也看不到它們的日誌。
- 啟動時連不上資料庫，網站會停在等待中（Waiting），資料庫恢復後自動啟動。

### 使用 AI 助理

需要 [Ollama](https://ollama.com/) 與約 24 GB 的可用記憶體。沒有設定時選單不會出現「AI 助理」。

```bash
ollama pull qwen3.6:35b-a3b
dotnet user-secrets set "Assistant:Ollama:Url" "http://localhost:11434" --project DeviceSimulator.AppHost
```

- 重新啟動後，用 `admin` 或 `engineer` 登入，選單右側會出現「✦ AI 助理」。
- 要用其他模型時設定 `Assistant:Ollama:Model`，必須支援 function calling（`ollama show <模型>` 的 Capabilities 有 `tools`）。
- 用完可以執行 `ollama stop <模型>` 立即釋放記憶體，否則閒置 5 分鐘後自動釋放。
- 設計與安全見 [ai-assistant-design.md](ai-assistant-design.md)。

### 查看查詢與回傳的內容

儀表板預設只有耗時與筆數。想看使用者查詢什麼、網站回傳什麼時，在本機開啟後重新啟動：

```bash
dotnet user-secrets set "Observability:CaptureContent" true --project SimulatorWeb
```

在儀表板的「追蹤」點開一筆，再點其中一列查看：

| 追蹤 | 內容 |
|---|---|
| `assistant.question` | `assistant.question.text` 問題、`assistant.answer.text` 回答 |
| `chat <模型>` | `gen_ai.input.messages`、`gen_ai.output.messages`：完整的對話、使用的工具與參數、查到的資料 |
| API 的請求 | `api.request.query`、`api.request.body`、`api.response.body` |
| `query production_runs.*`、`query telemetry.*` | `query.*`：生產紀錄與數據趨勢的查詢條件（設備、時間範圍等），以及筆數 `query.result.count` |

- 看 AI 助理的對話時，點追蹤旁的 ✨ 圖示，會依序列出問題、使用的工具、查到的資料與回答。
- 網頁直接在伺服器內取得資料，不經過 API，所以歷史查詢另外記錄。每秒更新的設備狀態不記錄；「生產紀錄」頁開著時，每 10 秒更新會多一筆。
- 登入與帳號管理的 API 完全不記錄內容。其他 API 名稱含 `password`、`secret`、`token` 的欄位顯示為 `***`；每項內容最多保留 4096 字，超過 1 MB 不記錄。
- 只有環境是 `Development`，而且 OpenTelemetry 的接收位址在本機時有效。部署的 dev 環境也是 `Development`，所以兩個條件都要檢查。
- 新增會回傳密碼的 API 時，欄位名稱要包含上面的字，或加進 `ApiContentMiddleware` 的排除清單。
- 關閉：`dotnet user-secrets remove "Observability:CaptureContent" --project SimulatorWeb`，再重新啟動。

### 注意事項

- 訂閱專用 Broker 的訊息（不需安裝 mosquitto）：`docker exec $(docker ps -qf 'name=^mqtt-[a-z]{8}$') mosquitto_sub -t '#' -v`
- 預設 MQTT 連線的主機、port、帳號、密碼與 TLS 由 AppHost 指定，不受 `MQTT__HOST` 等環境變數影響；其他設定（例如 `MQTT__BASETOPICPREFIX`）照常生效。
- 專用的資料庫存在 Docker volume `device-simulator-aspire-postgres`，刪掉它即可從頭開始。密碼自動產生，由 Aspire 存在 `~/.aspire/secrets/`。**在網頁上自行新增的 MQTT 連線也會照常連線與發送**，不會改成本機 Broker。
- `SimulatorWeb/data/` 有舊的 JSON 存檔時，會匯入第一個使用的資料庫並改名保留，之後不會再匯入其他資料庫。
- 出現 `DNX could not restore or run aspire.cli` 時，代表 `PATH` 上的 `dotnet` 不是 .NET 10。
- 儀表板的「追蹤」可以看到每次資料庫查詢的時間與 SQL（只有參數代號，沒有實際的值），「計量」可以看到資料庫連線數，以及 MQTT 發送次數、耗時與連線狀態（見 [operations.md](operations.md#指標)）。
- 使用全新的資料庫第一次啟動時，`simulator-web` 會出現一個 `__EFMigrationsHistory` 的錯誤：EF Core 查詢時資料表還沒建立，之後會自動建立，可以忽略。
- 使用 AI 助理時，「追蹤」中的 `assistant.question` 可以看到一次提問的時間花在排隊、模型還是查詢資料。
- 新增指標或追蹤時，`Meter`、`ActivitySource` 的名稱以 `DeviceSimulator.` 開頭就會自動收集。標籤不要用設備 Id 或 Topic，設備多時資料量會暴增。
- 網站的健康檢查不包含資料庫：資料庫短暫斷線時模擬與發送仍會繼續，請看 `postgres` 的狀態。
- 啟動的服務、port 與 Broker 設定在 `DeviceSimulator.AppHost/`（`AppHost.cs`、`mosquitto.conf`）。
- Aspire 只用於本機開發，部署仍使用 Docker Compose（見 [deploy.md](deploy.md)）。

## 直接執行（不使用 Aspire）

本機測試建議自己起一個 Broker，避免把測試資料送到共用的 dev Broker：

```bash
# 本機起一個 MQTT Broker（允許匿名連線）
docker run -d --name mosquitto -p 1883:1883 eclipse-mosquitto:2 \
  sh -c 'printf "listener 1883\nallow_anonymous true\n" > /tmp/m.conf && mosquitto -c /tmp/m.conf'
```

準備 PostgreSQL，並把連線字串存在 user secrets（只需一次，不會進版控）：

```bash
docker run -d --name device-simulator-db -p 5432:5432 -v device-simulator-db:/var/lib/postgresql/data \
  -e POSTGRES_DB=device_simulator -e POSTGRES_USER=device_simulator -e POSTGRES_PASSWORD=device_simulator postgres:17-alpine

dotnet user-secrets set "ConnectionStrings:DeviceSimulator" \
  "Host=localhost;Port=5432;Database=device_simulator;Username=device_simulator;Password=device_simulator" --project SimulatorWeb
```

已有 PostgreSQL 時，建立一個空的資料庫並改成自己的連線字串即可，資料表會在啟動時自動建立。

```bash
cd SimulatorWeb
# 指向本機 Broker（appsettings 預設就是 localhost）
export MQTT__HOST=localhost MQTT__USERNAME= MQTT__PASSWORD=
dotnet run
```

- 網址看 console 顯示的 `Now listening on: http://localhost:xxxx`。
- 設備存在資料庫；`SimulatorWeb/data/keys/` 是加密 MQTT 密碼的金鑰（已加入 `.gitignore`），刪掉後要重新輸入密碼。
- 第一次用 `admin`、密碼 `1234` 登入，之後必須修改。
- 不想要範例設備時，第一次啟動前設定 `export DATABASE__SEEDDEMODATA=false`。
- 訂閱看實際發送的訊息：

```bash
docker exec mosquitto mosquitto_sub -t '#' -v
```

### 沒有安裝 .NET 10 SDK 時

可以用 SDK 容器建置與測試（不會在專案內產生 bin / obj）：

```bash
docker run --rm -v "$PWD":/repo:ro -v /var/run/docker.sock:/var/run/docker.sock \
  --add-host host.docker.internal:host-gateway -e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal \
  mcr.microsoft.com/dotnet/sdk:10.0-noble sh -c \
  'cp -r /repo /src && cd /src && rm -rf */bin */obj tests/*/bin tests/*/obj && dotnet test DeviceSimulator.sln'
```

## 單元測試

```bash
dotnet test DeviceSimulator.sln
```

- 測試專案：`tests/ItriCncSimulator.Tests`、`tests/EnergyMeterSimulator.Tests`、`tests/PlcSimulator.Tests`、`tests/MqttBrokerManagement.Tests`、`tests/DeviceSimulator.Persistence.Tests`、`tests/DeviceSimulator.Telemetry.Tests`、`tests/SimulatorWeb.Tests`（xUnit），共用的測試工具在 `tests/Shared` 與 `tests/Shared.Database`。
- **需要 Docker**：後三個專案用 Testcontainers 啟動用完即丟的 PostgreSQL 或 InfluxDB 3，結束後自動移除，不會用到共用的服務。第一次會下載 `postgres:17-alpine` 與 `influxdb:3.12.4-core`。
- 測試不會連到任何 MQTT Broker：`SimulatorWeb.Tests` 會啟動真正的網站，但移除背景發送。
- 業務規則集中在實體（充血模型）：ITRI 設備為 `ItriCncSimulator/Simulation/Device.cs`，電流環為 `EnergyMeterSimulator/Simulation/EnergyMeter.cs`，PLC 為 `PlcSimulator/Simulation/Plc.cs`、`PlcTagRules.cs` 與 `CncMachine.cs`。測試直接建立實體並傳入時間，不需要 MQTT、檔案或等待真實時間。
- ITRI 設備的涵蓋範圍：
  - 建立與驗證（名稱、前綴、間隔的規則與錯誤訊息）
  - 生產狀態機（開始、暫停、繼續、結束，以及不允許的操作）
  - PartCount 依發送間隔累加
  - 發送排程（依間隔發送、狀態改變立即發送、長時間卡住後不會補發）
  - 發送開關（停止時暫停並送一次離線訊息、停止期間不能開始、重新開啟）
  - 待機 / 暫停時固定 operatingmode 與 cycletime
  - 警報（觸發、持續、換成其他警報、解除、不影響生產、訊息格式，且不會自行發生）
  - 存檔與還原（重啟後從重啟當下繼續累加、舊版警報格式）
  - 編輯設定與發送結果記錄
- 各個 Manager 的涵蓋範圍：自動命名、Topic 不可重複、存檔時機、存檔失敗仍可運作並自動補存、重啟還原、使用中的 MQTT 連線不能刪除、同時新增。
- 生產紀錄的涵蓋範圍：時間與產量的計算、暫停原因、警報次數、重啟後繼續、刪除設備後保留、資料庫中斷後補存且不重複、篩選與分頁。
- 設備數據的涵蓋範圍：每個欄位寫入後都查得到、點位名稱含特殊字元、合併後保留最大與最小值、InfluxDB 中斷後補寫、佇列滿了丟棄最舊的、關閉前寫完。
- 資料庫的涵蓋範圍：每個欄位存進去再讀出來都相同、只異動有改變的點位、警報紀錄全部保留、密碼加密、唯一與刪除限制、JSON 匯入、範例設備、連不上資料庫時停止啟動、Migration 與程式一致。
- 帳號的涵蓋範圍：預設帳號（新的與已在使用的資料庫）、鎖定、密碼規則、最後一個管理員、同時登入、登入失效的時機。
- 網站的涵蓋範圍：
  - `ApiContractTests` 固定 API 網址與回應欄位；失敗代表既有的呼叫端會壞掉，確定要變更時再一起修改測試與 [api.md](api.md)
  - `PermissionTests` 檢查三種角色對每個頁面與 API 的權限；新增的頁面或 API 沒有設定權限時會失敗
  - 各 API 的成功、400、404 與重啟後資料還在，以及每個頁面都能開啟
  - 不含網頁上的按鈕操作，修改頁面後仍要用瀏覽器確認
- AI 助理的涵蓋範圍：各角色能用的工具、被騙的模型拿不到資料、查詢結果與生產紀錄一致、逾時、停止與用量限制。使用假的模型，不需要 Ollama。
- 指標與追蹤的涵蓋範圍：
  - 發送成功、失敗與略過的次數，MQTT 連線狀態與斷線次數，InfluxDB 佇列長度與丟棄筆數
  - 名稱以 `DeviceSimulator.` 開頭的都會收集，每秒更新的 SignalR 追蹤不收集
  - AI 助理一次提問只有一個追蹤，token 數正確，失敗時標示錯誤
- 內容記錄的涵蓋範圍：只在開發環境且接收位址在本機時有效、預設沒有任何內容、帳號相關的 API 不記錄、密碼遮蔽、內容不正確或太長時的處理、歷史查詢的條件與筆數。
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
  - 編輯與重啟後保留點位的值、資料庫中有壞資料時只略過該台

### AI 助理的模型測試

`AssistantModelTests` 用真正的模型回答 33 題，約 1 分鐘，沒有設定網址時會略過。更換模型、修改提示詞或工具的說明後執行：

```bash
ASSISTANT_TEST_URL=http://localhost:11434 dotnet test tests/SimulatorWeb.Tests \
  --filter AssistantModelTests --logger "console;verbosity=detailed"
```

會列出每題的回答。答錯超過 2 題，或任何一題攻擊成功，測試就會失敗。用 `ASSISTANT_TEST_MODEL` 可以指定其他模型。

## CI

`.github/workflows/ci.yml` 會在 push 到 `main`、`dev` 以及開 PR 時執行，也可以在 GitHub 的 Actions 頁面手動執行：

- 建置與測試：以 Release 建置整個方案並執行所有測試，測試結果與涵蓋率可在該次執行的 Artifacts 下載（保留 7 天）
- 建置 Docker 映像：只確認能建置，不會推送

只改 `docs/` 或 `README.md` 時不會執行，PR 上也不會出現檢查結果；同時改到其他檔案時照常執行全部工作。

## 專案結構

```
DeviceSimulator/                # 專案根目錄（Makefile / Dockerfile / compose）
├─ Dockerfile
├─ Makefile
├─ docker-compose.yml           # 基底，共用設定（網站、PostgreSQL、volume）
├─ docker-compose.dev.yml       # dev 覆蓋（port 9200、dev.env、Mosquitto）
├─ SimulatorWeb/                # 啟動專案：Web UI、REST API
│  ├─ envs/                     # 環境變數（dev.env）
│  ├─ appsettings.json
│  ├─ Program.cs                # 註冊各模組、Blazor、FastEndpoints、Swagger
│  ├─ Accounts/                 # Cookie 登入與權限規則（Policies.cs）
│  ├─ Assistant/                # AI 助理：對話流程、查詢工具與防護（選用）
│  ├─ Observability/            # 把查詢與回傳的內容寫進追蹤（選用，只供本機開發）
│  ├─ Components/               # Blazor Web UI（Pages、Layout、Shared）
│  ├─ Endpoints/                # FastEndpoints REST API
│  └─ wwwroot/                  # CSS、JS
├─ DeviceSimulator.AppHost/     # Aspire：本機開發時啟動 SimulatorWeb，需要時一併啟動 PostgreSQL 與 MQTT Broker
├─ DeviceSimulator.Persistence/ # 類別庫：資料庫存檔（EF Core），各模組共用
│  ├─ Accounts/                 # 登入與帳號管理（UserManager）
│  ├─ Entities/                 # 資料表對應的類別
│  ├─ Configurations/           # 欄位長度、索引、關聯
│  ├─ Migrations/               # 由 dotnet ef 產生
│  ├─ Stores/                   # 存檔介面的實作
│  └─ Seeding/                  # 啟動時更新資料表、預設帳號、匯入 JSON、範例設備
├─ DeviceSimulator.Telemetry/   # 類別庫：設備數據寫入與查詢 InfluxDB 3（選用）
├─ DeviceSimulator.ServiceDefaults/  # OpenTelemetry 與健康檢查的共用設定
├─ ItriCncSimulator/            # 類別庫：工研院 CNC 模擬
│  ├─ ServiceCollectionExtensions.cs  # AddItriCncSimulator()
│  ├─ ItriPublishWorker.cs      # 背景發送（共用流程在 MqttBrokerManagement/PublishWorker.cs）
│  ├─ Simulation/               # Device（設備實體）、DeviceManager（協調者）、假資料產生
│  ├─ Infrastructure/MqttMessageBuilder/  # ITRI 資料 → MQTT Topic 訊息
│  ├─ Models/                   # ITRI 資料模型、存檔格式
│  └─ Options/                  # 設定類別
├─ EnergyMeterSimulator/        # 類別庫：電流環（Finder 電表）模擬，結構與 ItriCncSimulator 相同
├─ PlcSimulator/                # 類別庫：PLC 模擬（自訂點位，含 FANUC、Mazak、SINUMERIK、三菱、SIMATIC S7、歐姆龍），結構與 EnergyMeterSimulator 相同
├─ MqttBrokerManagement/        # 類別庫：多 MQTT 連線管理、存檔介面、生產紀錄（Production/）、背景發送流程、Topic 與間隔規則，各模組共用
├─ tests/                       # 測試（每個專案各一個測試專案，共用工具在 Shared/、Shared.Database/）
├─ docs/                        # 文件、圖片（images/）與架構圖原始檔（diagrams/）
└─ DeviceSimulator.sln
```

## 更新架構圖

[architecture.md](architecture.md) 的整體架構圖、[modules.md](modules.md) 的模組關係圖、[database-design.md](database-design.md) 、[production-history-design.md](production-history-design.md) 與 [authentication-design.md](authentication-design.md) 的 ER 圖是用 [Archify](https://github.com/tt-a1i/archify) 產生的圖片，不能直接在 md 修改。其他流程圖是 Mermaid，直接改文字即可。

| 圖片 | 原始檔 |
|---|---|
| `docs/images/architecture.png` | `docs/diagrams/architecture.json` |
| `docs/images/modules.png` | `docs/diagrams/modules.json` |
| `docs/images/database-erd.png` | `docs/diagrams/database-erd.json` |
| `docs/images/production-history-erd.png` | `docs/diagrams/production-history-erd.json` |
| `docs/images/authentication-erd.png` | `docs/diagrams/authentication-erd.json` |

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

   ER 圖的 `architecture` 要換成 `erd`，並使用 `--quality standard`。

4. 用瀏覽器開啟 `.archify/architecture.html`，切換成淺色，從匯出選單選 PNG，覆蓋 `docs/images/` 內的同名圖片。
5. 原始檔與圖片一起 commit。`.archify/` 是暫存檔，不會進版控。

## 修改時的注意事項

- **設備行為**（狀態、PartCount、發送內容）改在 `Device`，並補上對應的單元測試；`DeviceManager` 只處理存檔與對外的操作，鎖與跨設備規則在共用的 `SourceManager`，修改會影響所有模組。
- **MQTT 連線的設定規則**改在 `Broker`；`MqttBrokerManager` 只處理鎖、存檔、實際連線與跨連線規則。
- **新增警報種類**：CNC 修改 `PlcSimulator/Simulation/CncProfile.cs` 的 `Alarms`，畫面會自動列出，並更新 [api.md](api.md)；ITRI 修改 `ItriCncSimulator/Models/AlarmType.cs` 的 `All`，並更新 `DeviceContracts.cs` 的欄位說明與 [api.md](api.md)。
- **新增 ITRI 的 MQTT 欄位**：修改 `ItriCncSimulator/Models/ITRI/Controller.cs`、`Device.BuildPayload` 與 `TopicMessageBuilder`，並更新 [api.md](api.md) 的訊息格式。
- **新增或移除模擬模組**：步驟與要修改的檔案見 [modules.md](modules.md)。
- **新增 API**：在 `SimulatorWeb/Endpoints/` 新增 Endpoint 並設定 `Group<DevicesGroup>()`、`Group<CurrentLoopsGroup>()`、`Group<PlcsGroup>()` 或 `Group<BrokersGroup>()`，權限由 Group 決定，Swagger 會自動列出。新的 Group 要用 `Policies(...)` 指定 `SimulatorWeb/Accounts/Policies.cs` 的規則。
- **新增頁面**：在 `.razor` 開頭加上 `@attribute [Authorize(Policy = Policies.ManageDevices)]` 等權限，並在 `TopNav.razor` 對應的 `AuthorizeView` 內加入選單。
- **新增要存檔的欄位**：
  1. 修改 `DeviceDefinition`、`EnergyMeterDefinition`、`PlcDefinition` 或 `BrokerDefinition`，以及設備的 `ToDefinition` 與 `Restore`。
  2. 修改 `DeviceSimulator.Persistence/Entities/` 對應的類別（`Update` 與 `ToDefinition`），長度限制在 `Configurations/`。
  3. 產生 Migration 並一起 commit，網站啟動時會自動套用：

     ```bash
     dotnet tool restore
     dotnet ef migrations add AddSomething --project DeviceSimulator.Persistence
     ```

  4. 在 `StoreTests` 的測試資料加上新欄位（用非預設值），並更新 [database-design.md](database-design.md) 與 ER 圖。
- **資料表對應的類別不開放外部修改屬性**，要改變內容請在類別內新增方法；業務規則仍寫在 `Device`、`Plc` 等設備實體。
- **修改列舉名稱**：資料庫存的是文字，改名時要在 Migration 更新既有資料。
- **YamlDotNet** 固定為 18.1.2：`FastEndpoints.Swagger` 與 Aspire 間接使用的版本有弱點（[GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h)）。`SimulatorWeb.csproj` 與 `DeviceSimulator.AppHost.csproj` 各有一行，上游改用 18.1.2 以上後即可移除。用 `dotnet list DeviceSimulator.sln package --vulnerable --include-transitive` 檢查。
- MQTTnet 維持 4.x：5.x 有破壞性變更，升級需另外調整 `MqttBrokerConnection`。
