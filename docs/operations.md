# 部署、設定、操作與故障處理

## 部署（Docker + Makefile）

沒有 `make`（例如 Windows）或想交給 AI 部署時，請看[部署指南](deploy.md)。

所有指令都在專案根目錄（與 `Makefile`、`Dockerfile`、`docker-compose.yml` 同一層）執行：

```bash
cd /path/to/DeviceSimulator
ls Makefile Dockerfile docker-compose.yml
```

| 動作 | 指令 |
|---|---|
| 建立 Image | `make ENV=dev VERSION=0.0.1 build` |
| 啟動 Container | `make ENV=dev VERSION=0.0.1 up` |
| 停止並移除 Container（不會移除 Image） | `make ENV=dev VERSION=0.0.1 down` |
| 建立、推送、啟動 | `make ENV=dev VERSION=0.0.1 deploy` |

- `push` 只有設定 `REGISTRY` 時才會推送（未設定時跳過），例如 `make ENV=dev REGISTRY=myacr.azurecr.io VERSION=0.0.1 deploy`。
- 也可使用簡寫：`make build-dev`、`make up-dev`、`make down-dev` 等。

| 環境 | Web UI / API | Container 名稱 | compose 檔 |
|---|---|---|---|
| dev | `http://<host>:9200` | `mockcnc-dev` | `docker-compose.yml` + `docker-compose.dev.yml` |

- Container 內部 port 為 8080，以非 root 使用者（uid 10001）執行，時區為 `Asia/Taipei`。
- 資料存在兩個 volume，重建 Container 後仍會保留，**刪除就會遺失**：

  | Volume | 內容 | 遺失時 |
  |---|---|---|
  | `mockcnc-postgres` | PostgreSQL：設備、電流環、CNC、PLC、自行新增的 MQTT 連線與帳號 | 全部清空，重新建立範例設備與預設帳號（密碼回到 `1234`） |
  | `mockcnc-data`（掛在 `/app/data`） | 加密 MQTT 密碼的金鑰、改用資料庫之前的 JSON 存檔 | 要重新輸入 MQTT 密碼，所有人要重新登入 |

- 預設的 MQTT Broker 是一併啟動的 `mosquitto` 容器，允許匿名連線，沒有對外開放連接埠。查看訊息：`docker exec mockcnc-dev-mosquitto-1 mosquitto_sub -t '#' -v`。下游系統要接收資料時，請在「MQTT 連線」頁新增兩邊都連得到的 Broker。
- PostgreSQL 沒有對外開放連接埠。查詢資料：`docker exec -it mockcnc-dev-postgres-1 psql -U device_simulator`。
- 備份與還原見 [deploy.md](deploy.md#步驟-3檢查是否已有舊版本)。
- 映像、容器、compose 專案與 volume 刻意沿用改名前的 `mockcnc` 名稱，避免已部署環境換到新的空 volume，請勿自行更改。
- 本機的 `SimulatorWeb/data/` 已由 `.dockerignore` 排除，不會包進映像；若修改金鑰的存放路徑，請一併更新 `.dockerignore`。

## 設定

設定來源依序為 `appsettings.json` → `appsettings.{環境}.json`（選用，目前沒有）→ 環境變數（`envs/dev.env`），後者覆蓋前者。環境變數以兩個底線表示階層，例如 `MQTT__HOST`。

```mermaid
flowchart LR
    A["appsettings.json"] --> B["appsettings.{環境}.json"] --> C["環境變數<br/>envs/dev.env"] --> R["實際生效的設定"]
```


| 設定 | 環境變數 | 預設值 | 說明 |
|---|---|---|---|
| `MQTT:Host` | `MQTT__HOST` | `localhost`，部署時為 `mosquitto` | 預設 MQTT 連線的主機，必填。部署在容器時不可用 `localhost`，那是容器自己 |
| `MQTT:Port` | `MQTT__PORT` | `1883` | |
| `MQTT:Username` | `MQTT__USERNAME` | | |
| `MQTT:Password` | `MQTT__PASSWORD` | | 明文，請勿外流 |
| `MQTT:ClientIdPrefix` | `MQTT__CLIENTIDPREFIX` | `mock-` | Client Id 的前綴，後面會加上隨機字串，所有 MQTT 連線共用 |
| `MQTT:UseTls` | `MQTT__USETLS` | `false` | |
| `MQTT:AllowUntrustedCertificate` | `MQTT__ALLOWUNTRUSTEDCERTIFICATE` | `false` | TLS 時不驗證伺服器憑證，Broker 使用自簽憑證時才開啟；連線仍加密，但無法確認對方身分 |
| `MQTT:BaseTopicPrefix` | `MQTT__BASETOPICPREFIX` | | 新增設備選擇預設連線時帶入的 Topic 前綴 |
| `Worker:IntervalMs` | `WORKER__INTERVALMS` | `1000` | 新增設備時預設的發送間隔（毫秒），每台設備可個別調整 |
| `CurrentLoop:IntervalMs` | `CURRENTLOOP__INTERVALMS` | `3000` | 新增電流環時預設的發送間隔（毫秒） |
| `Plc:IntervalMs` | `PLC__INTERVALMS` | `1000` | 新增 PLC、CNC 時預設的發送間隔（毫秒） |
| `ConnectionStrings:DeviceSimulator` | `ConnectionStrings__DeviceSimulator` | | PostgreSQL 連線字串，必填。部署時由 `docker-compose.yml` 設定 |
| `Auth:Seed:AdminPassword`、`Auth:Seed:EngineerPassword` | `AUTH__SEED__ADMINPASSWORD`、`AUTH__SEED__ENGINEERPASSWORD` | `1234` | 預設帳號的初始密碼，只在第一次建立時使用，首次登入必須修改 |
| `Auth:ResetAdminPassword` | `AUTH__RESETADMINPASSWORD` | 空的 | 忘記管理員密碼時使用，見[帳號與登入](#帳號與登入) |
| `Database:SeedDemoData` | `DATABASE__SEEDDEMODATA` | `true` | 資料庫是空的時建立範例設備（預設不發送） |
| `Database:StartupTimeoutSeconds` | `DATABASE__STARTUPTIMEOUTSECONDS` | `30` | 啟動時等待資料庫的秒數，超過就停止啟動 |
| `Telemetry:Influx:Url` | `TELEMETRY__INFLUX__URL` | 空的 | InfluxDB 3 的位址，例：`http://localhost:8181`。空的代表不記錄設備數據 |
| `Telemetry:Influx:Token` | `TELEMETRY__INFLUX__TOKEN` | 空的 | InfluxDB 的 token，不要寫進版控的檔案 |
| `Telemetry:Influx:Database` | `TELEMETRY__INFLUX__DATABASE` | `device_simulator` | 不存在時自動建立，保留 30 天 |
| `Assistant:Ollama:Url` | `ASSISTANT__OLLAMA__URL` | 空的 | AI 助理使用的 Ollama，例：`http://localhost:11434`。空的代表不啟用，部署環境不設定 |
| `Assistant:Ollama:Model` | `ASSISTANT__OLLAMA__MODEL` | `qwen3.6:35b-a3b` | 必須支援 function calling |
| `Observability:CaptureContent` | `OBSERVABILITY__CAPTURECONTENT` | `false` | 把 AI 助理的對話、API 的內容與歷史查詢的條件寫進追蹤，**只供本機開發**。環境不是 `Development`，或 OpenTelemetry 的接收位址不是本機時無效，日誌會說明原因。見 [development.md](development.md#查看查詢與回傳的內容) |
| `Storage:KeysDirectory` | `STORAGE__KEYSDIRECTORY` | `data/keys` | 加密 MQTT 密碼與登入 Cookie 的金鑰（相對於 `/app`） |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | 同左 | | OpenTelemetry 的接收位址。有設定時才會送出日誌、指標與追蹤（包含資料庫查詢的 SQL，不含參數的值）；用 Aspire 啟動時會自動帶入，部署時預設不啟用。自訂的指標見[指標](#指標) |

- `MQTT:Host`、`MQTT:Port` 與三個 `IntervalMs`（1000～3600000）在啟動時檢查，不正確就停止啟動，並在日誌說明原因。
- 設定檔中的 MQTT 是**預設連線**，畫面與 API 都無法修改或刪除，要改請改設定後重啟。
- 其他 MQTT 連線在「MQTT 連線」頁或 `/api/mqtt-brokers` 新增，存在資料庫，密碼會加密。
- 資料庫密碼預設為 `device_simulator`，只有同一個 compose 的容器連得到。要更換請在**第一次啟動前**設定環境變數 `POSTGRES_PASSWORD`；資料庫建立後再改這個變數不會更新密碼，網站會連不上。
- 舊版的 JSON 存檔位置（`Storage:BrokersFile`、`DevicesDirectory`、`DevicesFile`、`CurrentLoopsFile`、`PlcsFile`）仍可設定，只在第一次啟動匯入時使用。

## 指標

設定 `OTEL_EXPORTER_OTLP_ENDPOINT` 後，除了 HTTP、.NET 與 PostgreSQL 的指標，還會送出：

| 名稱 | 標籤 | 說明 |
|---|---|---|
| `device_simulator.publish.count` | `module`、`broker`、`result` | 設備發送的次數。`result` 為 `success`、`failed`，或 `skipped`（尚未連線，沒有嘗試發送） |
| `device_simulator.publish.duration` | `module`、`broker`、`result` | 一台設備發送一次的秒數，不含略過的 |
| `device_simulator.publish.cycle.duration` | `module` | 一輪發送的秒數，包含存檔。經常超過 0.2 秒代表發送開始落後 |
| `device_simulator.mqtt.connection.up` | `broker` | 1 已連線，0 未連線 |
| `device_simulator.mqtt.connection.lost` | `broker` | 已連線後中斷並重新連線的次數 |
| `device_simulator.telemetry.queue.length` | | 等待寫入 InfluxDB 的筆數，最多 5 萬。持續增加代表寫入跟不上或 InfluxDB 中斷。有設定 InfluxDB 才有 |
| `device_simulator.telemetry.dropped` | | 佇列已滿而丟棄的筆數，大於 0 代表設備數據有遺失。有設定 InfluxDB 才有 |

QoS 是 0，`success` 代表已經送出，不保證 Broker 已收到。

啟用 AI 助理時，還會送出：

| 名稱 | 種類 | 說明 |
|---|---|---|
| `gen_ai.client.operation.duration` | 指標 | 每次呼叫模型的秒數 |
| `gen_ai.client.operation.time_to_first_chunk` | 指標 | 送出後到模型開始回應的秒數，第一次使用時會包含載入模型的時間 |
| `gen_ai.client.operation.time_per_output_chunk` | 指標 | 開始回應後，每段輸出間隔的秒數 |
| `gen_ai.client.token.usage` | 指標 | 輸入與輸出的 token 數，以 `gen_ai.token.type` 區分 |
| `assistant.question` | 追蹤 | 一次提問的完整過程，底下有排隊（`assistant.queue`）、每次呼叫模型（`chat <模型>`）與查詢資料（`execute_tool <工具>`）的耗時 |

預設不包含問題、回答與查詢參數，本機開發時可以[開啟](development.md#查看查詢與回傳的內容)；任何情況都不加上使用者名稱。`gen_ai.*` 是 OpenTelemetry 仍在實驗階段的標準，更新 `Microsoft.Extensions.AI` 後名稱可能改變。

## 帳號與登入

- **第一次使用**：用 `admin` 登入，初始密碼 `1234`，依畫面修改後才能使用其他頁面。`engineer`（設備工程師）也一樣。請在部署後立刻修改。
- **新增帳號**：管理員到「帳號管理」頁新增，系統會產生密碼並**只顯示一次**，請交給對方。對方首次登入必須修改。
- **有人忘記密碼**：在「帳號管理」按「重設密碼」，把新密碼交給對方。
- **連續輸錯 5 次會鎖定 15 分鐘**，管理員可以按「解除鎖定」。
- **離職或不再使用**：停用或刪除帳號，已開啟的畫面最慢 1 分鐘後失效。
- **忘記管理員密碼**：
  1. 在 `SimulatorWeb/envs/dev.env` 暫時加上一行 `AUTH__RESETADMINPASSWORD=<暫時的密碼>`，重新執行部署的啟動步驟。
  2. 用 `admin` 與暫時的密碼登入，並修改密碼。`admin` 被停用、鎖定或刪除時也會恢復。
  3. 刪除那一行，再重新執行一次啟動步驟，否則每次啟動都會重設。這個檔案在版本控制中，請勿 commit。

各角色能使用的功能見 [authentication-design.md](authentication-design.md#角色權限)。

## 日常操作

- **新增設備**：ITRI CNC 頁右上角「＋ 新增設備」，可設定名稱、MQTT 連線、Topic 前綴、發送間隔，下方會即時預覽要發送的 Topic。新增後立即以待機狀態開始發送。
- **生產控制**：每列的「開始 / 暫停 / 繼續 / 結束」，或勾選多台後在批次列一次操作。
- **警報**：每列的「⚠ 警報」可選擇要觸發的警報，持續到按「解除警報」為止，生產不會停止；勾選多台後也可在批次列一次觸發或解除。警報中的設備會在生產狀態下方標示。
- **停止發送**：關閉「發送」開關即可讓設備完全不發送（例如不想在共用 Broker 上產生資料、或要測試下游如何處理機台離線）。
- **切換 MQTT 連線**：編輯設備改選連線；若 Topic 前綴還是原連線的預設值，會自動換成新連線的預設前綴。
- **查看實際發送內容**：設備列「最近發送」旁的「訊息 ▾」可展開最近一次發送的 11 則訊息；或用 `GET /api/devices/{id}` 的 `lastMessages`。
- **電流環**：在電流環頁新增後以待機狀態開始發送，再切換運轉 / 待機 / 停機。要取代或接續下游已有資料的電表時，「起始累計用電量」填它最後的讀值，否則下游會算出異常的用電。
- **PLC**：在 PLC 頁新增，類別可選通用，或會檢查位址格式的 SIMATIC S7、三菱 MELSEC、歐姆龍 SYSMAC，表單已帶入範例點位，可自行增減。每個發送間隔點位變化一次；要模擬特定的訊號（例如警報），編輯該點位的固定值即可，儲存後立即發送。按 STOP 時數值停住但仍持續發送。
- **CNC**：在 CNC 頁新增時選擇 FANUC、Mazak、SINUMERIK 或三菱 M80 / M800，會帶入主軸、進給、座標與狀態訊號等範例點位並開始加工。在列表的狀態欄切換加工中、進給保持、警報、緊急停止或待機，相關點位會一起改變並立即發送；警報可從選單挑選種類，發生時狀態欄與戰情看板會顯示代號與訊息，改選「加工中」或「待機」即解除。舊版建立的 FANUC 沒有 `AlarmType`（警報類別）點位，需要時請自行新增，變化方式選「連動」。
- **大螢幕展示**：不用登入。戰情看板以頁籤分開 ITRI CNC、CNC、PLC 與電流環，網址分別為 `/?tab=itri`（只開 `/` 也是 ITRI CNC）、`/?tab=cncs`、`/?tab=plcs` 與 `/?tab=power-analyzers`（舊網址 `/?tab=current-loops` 仍可使用），不同螢幕可各開一頁。右上角「全螢幕」，「色調」可切換淺色（預設）、深海藍、石板灰、純黑，選擇會記在該瀏覽器。

## 故障處理

| 現象 | 可能原因與處理 |
|---|---|
| 設備顯示「⚠ 發送失敗」：MQTT「名稱」尚未連線，略過發送 | 該設備使用的 MQTT 連線連不上。到「MQTT 連線」頁看紅色卡片上的錯誤原因，確認 Host、Port、帳號密碼、TLS 設定與網路；連線恢復後會自動重連並繼續發送 |
| MQTT 連線錯誤為 NotAuthorized / BadUserNameOrPassword | 帳號或密碼錯誤，編輯連線修正後會立即重新連線 |
| MQTT 連線錯誤為無法解析主機 / 連線逾時 | Host 打錯，或 Container 無法連到 Broker（檢查 DNS、防火牆、Broker 是否啟動） |
| 待機中的設備仍在發送 | 正常行為：待機代表機台開機但沒在生產，會以 `operatingstatus = 0` 持續回報。要完全不發送請關閉「發送」開關 |
| 登入顯示「帳號或密碼不正確」，但密碼沒有錯 | 帳號可能已停用，請管理員到「帳號管理」頁確認 |
| 登入顯示「嘗試次數過多，請稍後再試」 | 連續輸錯 5 次，等 15 分鐘，或請管理員解除鎖定 |
| 程式呼叫 API 收到 401 或 403 | 401 是沒有登入或登入已過期，做法見 [api.md](api.md)；403 是角色沒有權限，或還沒修改初始密碼 |
| 按「開始」沒有反應（按鈕是灰的） | 設備已停止發送，請先開啟「發送」開關 |
| 「⚠ 警報」按鈕是灰的 | 設備已停止發送，請先開啟「發送」開關 |
| 戰情看板的電流曲線是空白或只有一小段 | 讀值只保留在記憶體，服務剛重啟或剛新增時會重新累積，約 5 分鐘後畫滿；停止發送或發送失敗的期間會留空 |
| 無法刪除 MQTT 連線 | 仍有 ITRI 設備、電流環、CNC 或 PLC 使用該連線，先改到其他連線或刪除 |
| 重建 Container 後設備不見了 | 沒有掛載 volume，或 volume 被刪除。請使用 Makefile / compose 啟動（已設定 `mockcnc-postgres`） |
| 網站無法啟動，日誌出現「無法使用資料庫」 | 連不上 PostgreSQL，或帳號密碼錯誤。用 `docker ps` 確認 `mockcnc-dev-postgres-1` 是 `healthy`，並檢查 `ConnectionStrings__DeviceSimulator` |
| 日誌出現「[Telemetry] 無法使用 InfluxDB」 | 連不上、token 錯誤，或資料庫數量已達上限（免費版 5 個），看訊息後面的原因。模擬與發送不受影響，恢復後自動補寫；等待寫入的數據最多 5 萬筆，超過會丟棄最舊的，網站重啟則會遺失 |
| 選單沒有「AI 助理」 | 沒有設定 `Assistant:Ollama:Url`（部署環境預設如此），或沒有登入 |
| AI 助理顯示「暫時無法使用」 | 連不上 Ollama，或沒有下載設定的模型，看日誌中「[AI] 無法取得回答」後面的原因。其他功能不受影響 |
| 日誌出現「存檔失敗，下次存檔時重試」 | 資料庫暫時中斷。模擬與發送會繼續，恢復後約 30 秒內自動補存；在那之前重啟會遺失尚未存檔的變更 |
| 日誌出現「MQTT 密碼無法解密」 | `data/keys` 的金鑰遺失或換過。到「MQTT 連線」頁重新輸入密碼 |
| 日誌出現「[Import] 略過…」 | 舊的 JSON 存檔有內容不正確，其他項目已匯入。原始資料保留在 `data/` 的 `*.migrated-時間戳記`，可參考內容在網頁上重新新增 |
| 發送失敗：發送逾時（5 秒），重新連線 | Broker 或網路卡住，收不進資料。服務會自動重連；持續發生時檢查 Broker 負載與網路 |
| 日誌出現「存檔中的 … 設定不正確，已略過」 | 資料庫中某台 PLC 的內容不正確（多半是手動修改過），該台不會載入，但資料仍保留。修正 `plcs`、`plc_tags` 的內容後重啟 |
| 新增或編輯時顯示 Topic「…」已被其他…使用 | 同一個 MQTT 連線內已有設備發送到相同 Topic（包含其他種類的設備），請修改名稱或前綴 |
| 畫面底部出現「發生錯誤，請重新整理頁面。」或畫面停止更新 | Blazor 與伺服器的連線中斷（例如服務重啟），重新整理頁面即可 |

查看日誌：

```bash
docker logs -f mockcnc-dev
```
