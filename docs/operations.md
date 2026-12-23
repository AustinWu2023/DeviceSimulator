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
- 設備、電流環、CNC、PLC 與 MQTT 連線設定存在 volume `mockcnc-data`（掛在 `/app/data`），重建 Container 後仍會保留。**刪除這個 volume 會清空所有設備、電流環、CNC、PLC 與自行新增的 MQTT 連線。**
- 映像、容器、compose 專案與 volume 刻意沿用改名前的 `mockcnc` 名稱，避免已部署環境換到新的空 volume，請勿自行更改。
- 本機的 `SimulatorWeb/data/` 已由 `.dockerignore` 排除，不會包進映像；若修改存檔路徑，請一併更新 `.dockerignore`。

## 設定

設定來源依序為 `appsettings.json` → `appsettings.{環境}.json` → 環境變數（`envs/dev.env`），後者覆蓋前者。環境變數以兩個底線表示階層，例如 `MQTT__HOST`。

```mermaid
flowchart LR
    A["appsettings.json"] --> B["appsettings.{環境}.json"] --> C["環境變數<br/>envs/dev.env"] --> R["實際生效的設定"]
```


| 設定 | 環境變數 | 預設值 | 說明 |
|---|---|---|---|
| `MQTT:Host` | `MQTT__HOST` | | 預設 MQTT 連線的主機 |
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
| `Storage:DevicesDirectory` | `STORAGE__DEVICESDIRECTORY` | `data/devices` | 設備存檔資料夾（相對於 `/app`），每個 MQTT 連線一個子資料夾、每台設備一個檔 |
| `Storage:DevicesFile` | `STORAGE__DEVICESFILE` | `data/devices.json` | 舊版設備存檔，存在時於啟動時自動轉成新格式 |
| `Storage:CurrentLoopsFile` | `STORAGE__CURRENTLOOPSFILE` | `data/current-loops.json` | 電流環存檔路徑 |
| `Storage:PlcsFile` | `STORAGE__PLCSFILE` | `data/plcs.json` | PLC 與 CNC 存檔路徑 |
| `Storage:BrokersFile` | `STORAGE__BROKERSFILE` | `data/brokers.json` | MQTT 連線存檔路徑 |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | 同左 | | OpenTelemetry 的接收位址。有設定時才會送出日誌、指標與追蹤；用 Aspire 啟動時會自動帶入，部署時預設不啟用 |

- 設定檔中的 MQTT 是**預設連線**，畫面與 API 都無法修改或刪除，要改請改設定後重啟。
- 其他 MQTT 連線在「MQTT Broker」頁或 `/api/mqtt-brokers` 新增，存在 `data/brokers.json`。

## 日常操作

- **新增設備**：ITRI 頁右上角「＋ 新增設備」，可設定名稱、MQTT 連線、Topic 前綴、發送間隔，下方會即時預覽要發送的 Topic。新增後立即以待機狀態開始發送。
- **生產控制**：每列的「開始 / 暫停 / 繼續 / 結束」，或勾選多台後在批次列一次操作。
- **警報**：每列的「⚠ 警報」可選擇要觸發的警報，持續到按「解除警報」為止，生產不會停止；勾選多台後也可在批次列一次觸發或解除。警報中的設備會在生產狀態下方標示。
- **停止發送**：關閉「發送」開關即可讓設備完全不發送（例如不想在共用 Broker 上產生資料、或要測試下游如何處理機台離線）。
- **切換 MQTT 連線**：編輯設備改選連線；若 Topic 前綴還是原連線的預設值，會自動換成新連線的預設前綴。
- **查看實際發送內容**：設備列「最近發送」旁的「訊息 ▾」可展開最近一次發送的 11 則訊息；或用 `GET /api/devices/{id}` 的 `lastMessages`。
- **電流環**：在電流環頁新增後以待機狀態開始發送，再切換運轉 / 待機 / 停機。要取代或接續下游已有資料的電表時，「起始累計用電量」填它最後的讀值，否則下游會算出異常的用電。
- **PLC**：在 PLC 頁新增，類別可選通用，或會檢查位址格式的 SIMATIC S7、三菱 MELSEC、歐姆龍 SYSMAC，表單已帶入範例點位，可自行增減。每個發送間隔點位變化一次；要模擬特定的訊號（例如警報），編輯該點位的固定值即可，儲存後立即發送。按 STOP 時數值停住但仍持續發送。
- **CNC**：在 CNC 頁新增時選擇 FANUC、Mazak、SINUMERIK 或三菱 M80 / M800，會帶入主軸、進給、座標與狀態訊號等範例點位並開始加工。在列表的狀態欄切換加工中、進給保持、警報、緊急停止或待機，相關點位會一起改變並立即發送；警報可從選單挑選種類，發生時狀態欄與戰情看板會顯示代號與訊息，改選「加工中」或「待機」即解除。舊版建立的 FANUC 沒有 `AlarmType`（警報類別）點位，需要時請自行新增，變化方式選「連動」。
- **大螢幕展示**：戰情看板以頁籤分開 ITRI、電流環、CNC 與 PLC，網址分別為 `/?tab=itri`（只開 `/` 也是 ITRI）與 `/?tab=power-analyzers`（舊網址 `/?tab=current-loops` 仍可使用）、`/?tab=cncs`、`/?tab=plcs`，不同螢幕可各開一頁。右上角「全螢幕」，「色調」可切換深海藍、石板灰、淺色、純黑。

## 故障處理

| 現象 | 可能原因與處理 |
|---|---|
| 設備顯示「⚠ 發送失敗」：MQTT「名稱」尚未連線，略過發送 | 該設備使用的 MQTT 連線連不上。到「MQTT Broker」頁看紅色卡片上的錯誤原因，確認 Host、Port、帳號密碼、TLS 設定與網路；連線恢復後會自動重連並繼續發送 |
| MQTT 連線錯誤為 NotAuthorized / BadUserNameOrPassword | 帳號或密碼錯誤，編輯連線修正後會立即重新連線 |
| MQTT 連線錯誤為無法解析主機 / 連線逾時 | Host 打錯，或 Container 無法連到 Broker（檢查 DNS、防火牆、Broker 是否啟動） |
| 待機中的設備仍在發送 | 正常行為：待機代表機台開機但沒在生產，會以 `operatingstatus = 0` 持續回報。要完全不發送請關閉「發送」開關 |
| 按「開始」沒有反應（按鈕是灰的） | 設備已停止發送，請先開啟「發送」開關 |
| 「⚠ 警報」按鈕是灰的 | 設備已停止發送，請先開啟「發送」開關 |
| 戰情看板的電流曲線是空白或只有一小段 | 讀值只保留在記憶體，服務剛重啟或剛新增時會重新累積，約 5 分鐘後畫滿；停止發送或發送失敗的期間會留空 |
| 無法刪除 MQTT 連線 | 仍有 ITRI 設備、電流環、CNC 或 PLC 使用該連線，先改到其他連線或刪除 |
| 重建 Container 後設備不見了 | 沒有掛載 volume，或 volume 被刪除。請使用 Makefile / compose 啟動（已設定 `mockcnc-data`） |
| 日誌出現「設定檔格式錯誤，已備份為 …corrupt-…」 | 設備檔、`current-loops.json`、`plcs.json` 或 `brokers.json` 內容損毀，服務已備份原檔；設備檔只略過該設備，其他檔案則以空白清單啟動。可從備份檔手動修復後放回原路徑再重啟 |
| 發送失敗：發送逾時（5 秒），重新連線 | Broker 或網路卡住，收不進資料。服務會自動重連；持續發生時檢查 Broker 負載與網路 |
| 日誌出現「有 PLC 未載入，原始存檔已備份為 …invalid-…」 | 某台 PLC 的設定不正確（多半是手動修改過存檔），已略過。停止服務，從備份檔修正該台設定後放回 `plcs.json` 再啟動 |
| 新增或編輯時顯示 Topic「…」已被其他…使用 | 同一個 MQTT 連線內已有設備發送到相同 Topic（包含其他種類的設備），請修改名稱或前綴 |
| 畫面底部出現「發生錯誤，請重新整理頁面。」或畫面停止更新 | Blazor 與伺服器的連線中斷（例如服務重啟），重新整理頁面即可 |

查看日誌：

```bash
docker logs -f mockcnc-dev
```
