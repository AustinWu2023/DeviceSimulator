# 生產紀錄與設備數據設計

> **狀態**：兩個階段都已完成。設備數據是選用功能，要設定 InfluxDB 才會記錄。

## 摘要

| | 生產紀錄 | 設備數據 |
|---|---|---|
| 回答的問題 | 這台昨天生產幾次？每次多久、做幾件、為什麼停下來？ | 10:32 發生警報時，溫度和轉速是多少？ |
| 存在哪裡 | PostgreSQL，新增 2 張表 | InfluxDB 3，新增 3 張表 |
| 適用設備 | ITRI、CNC | ITRI、CNC、PLC、電流環 |
| 何時寫入 | 開始、暫停、繼續、警報、結束時，另外每 30 秒更新 | 每次發送時 |
| 保留多久 | 永久 | 30 天，到期自動刪除 |
| 沒有設定時 | 一定會記錄 | 沒有設定 InfluxDB 就不記錄，其他功能照常 |

PLC 和電流環沒有「一次生產」的概念，所以只有設備數據。

分兩個階段完成：先做生產紀錄，再做設備數據。

## ER Model

![ER Model：itri_devices 與 plcs 各有多筆 production_runs，沒有外來鍵；production_runs 有多筆 production_run_events；InfluxDB 有 itri_telemetry、energy_telemetry、plc_telemetry 三張獨立的表](images/production-history-erd.png)

左邊兩張現有的表只列出相關欄位，不會修改，完整內容見 [database-design.md](database-design.md)。型別後面有 `?` 代表可以是空值。InfluxDB 沒有外來鍵，用 `source_id`（設備 Id）加上時間查詢。

查「某次生產期間的溫度變化」的方式：先從 `production_runs` 取得設備 Id、開始與結束時間，再用這三個值查 InfluxDB。因此設備數據不需要另外存生產紀錄的 Id。

## 第一階段：生產紀錄

### 怎樣算一次生產

| | ITRI | CNC |
|---|---|---|
| 開始 | 待機時按「開始」 | 從待機切換為加工中 |
| 暫停 | 按「暫停」，或停止發送（等於關機） | 進給保持、警報、緊急停止，或 PLC 切換為 STOP |
| 繼續 | 再按「開始」 | 回到加工中，且 PLC 為 RUN |
| 結束 | 按「結束」 | 切換為待機 |
| 刪除設備 | 結束，原因記為 `DeviceDeleted` | 同左 |

- 一次生產可以包含很多件。CNC 約 76 秒完成一件，如果每件算一次，一台一天會超過 1,100 筆，反而不容易看。
- ITRI 的警報不會讓生產暫停，CNC 的會。這是兩者現有的行為，紀錄照實反映。
- **已經在生產中的設備**：第一次更新到這個版本時，從啟動當下開始記錄，不會推測先前的開始時間。範例設備也適用。當時是暫停中的設備，等到繼續加工才開始記錄。
- **網站關閉期間**不計入加工或暫停時間，和現有的累計時間一致。所以 `ended_at - started_at` 可能大於兩者相加。

### `production_runs`：生產紀錄

| 欄位 | 型別 | 鍵 | 可空 | 說明 |
|---|---|---|---|---|
| `id` | `uuid` | PK |  | |
| `source_type` | `varchar(20)` |  |  | Itri、Cnc |
| `source_id` | `uuid` |  |  | 設備 Id，**不是外來鍵**，原因見下方 |
| `source_name` | `varchar(100)` |  |  | 開始當時的設備名稱，之後改名不影響紀錄 |
| `program` | `varchar(50)` |  | 是 | 加工程式名稱 |
| `status` | `varchar(20)` |  |  | Running、Paused、Finished |
| `started_at` | `timestamptz` |  |  | 開始時間（UTC） |
| `ended_at` | `timestamptz` |  | 是 | 結束時間（UTC），空值代表還沒結束 |
| `end_reason` | `varchar(20)` |  | 是 | Completed、DeviceDeleted |
| `part_count_at_start` | `integer` |  |  | 開始時設備的件數。CNC 的件數不會歸零，要相減才是這次的產量 |
| `part_count` | `integer` |  |  | 這次的產量 |
| `active_seconds` | `double precision` |  |  | 加工時間 |
| `paused_seconds` | `double precision` |  |  | 暫停時間 |
| `alarm_count` | `integer` |  |  | 警報次數 |
| `event_count` | `integer` |  |  | 已存檔的事件數，用來略過重複的事件 |
| `updated_at` | `timestamptz` |  |  | 最後存檔時間（UTC） |

### `production_run_events`：生產期間的事件

| 欄位 | 型別 | 鍵 | 可空 | 說明 |
|---|---|---|---|---|
| `run_id` | `uuid` | PK、FK |  | 所屬的生產紀錄，一併刪除（→ `production_runs.id`） |
| `sequence` | `integer` | PK |  | 同一次生產內的順序，從 1 開始 |
| `type` | `varchar(20)` |  |  | Started、Paused、Resumed、AlarmRaised、AlarmCleared、Finished |
| `occurred_at` | `timestamptz` |  |  | 發生時間（UTC） |
| `reason` | `varchar(30)` |  | 是 | 暫停原因：Manual、PowerOff、FeedHold、Alarm、EmergencyStop、PlcStop |
| `alarm_code` | `varchar(30)` |  | 是 | 警報碼 |
| `message` | `varchar(200)` |  | 是 | 發生當時的警報訊息 |

寫入後不再修改。

### 索引與限制

| 資料表 | 內容 | 用途 |
|---|---|---|
| `production_runs` | 唯一：`source_id`，只限 `ended_at` 為空值 | 一台設備同時只能有一筆進行中的紀錄 |
| `production_runs` | 一般：`(source_id, started_at DESC)` | 查某台設備的歷史 |
| `production_runs` | 一般：`(started_at DESC)` | 查全部設備的歷史 |
| `production_run_events` | 主鍵：`(run_id, sequence)` | 依順序顯示一次生產的經過，也確保重試時不會重複寫入 |

### 設計重點

**ITRI 和 CNC 共用一張表。** 兩者要記錄的欄位完全相同，也需要放在同一個畫面比較。設備設定分開放是因為欄位差異大，這裡沒有這個問題。

**`source_id` 不設外來鍵。** 刪除設備後，生產紀錄仍要保留，並且還能用原本的 Id 查 InfluxDB。設成外來鍵的話，紀錄會跟著刪除，或是失去設備 Id。代價是資料庫不會檢查 Id 是否存在，由程式負責。

**和 `itri_alarm_logs` 有部分重複，兩者都保留。** `itri_alarm_logs` 記錄 ITRI 所有警報，包含沒有生產時發生的，也用來產生發送的 `alarmhistory`；`production_run_events` 只記錄生產期間的事件，並且包含 CNC。

**不用貧血模型。** `ProductionRun` 只能透過方法改變。設備用 `Observe` 回報目前的狀況，它自己判斷是暫停、繼續、警報或結束，並計算時間與產量，所以 ITRI 和 CNC 不需要各寫一套規則。

**由共用的 `SourceManager` 負責回報。** 每次操作的前後各回報一次，另外每 30 秒回報一次。操作前先回報，是因為 ITRI 結束生產時件數會歸零。模組只要提供設備目前的生產狀況，沒有提供的（電流環、一般 PLC）就不會記錄。

**存檔失敗會重試。** 沿用現有的重試機制，以每一筆生產紀錄為單位。存檔介面是 `IProductionRunStore`，查詢介面是 `IProductionRunQuery`。資料庫中斷時生產繼續，恢復後補上，中斷期間結束的紀錄也不會遺失；但如果在恢復前關閉網站，還沒存檔的部分就會遺失。

### API 與畫面

| 項目 | 內容 |
|---|---|
| `GET /api/production-runs` | 清單，可依設備、種類、開始時間、狀態篩選，分頁 |
| `GET /api/production-runs/{id}` | 單筆內容與事件 |
| 「生產紀錄」頁 | 清單與篩選；點開後依時間顯示開始、暫停、警報與結束 |

只能查詢，不能從畫面修改或刪除。

## 第二階段：設備數據

### 寫入流程

```mermaid
flowchart LR
    Worker["PublishWorker<br/>三種設備共用"] --> Mqtt["發送 MQTT"]
    Mqtt -- "發送後，成功或失敗都記錄" --> Queue["記憶體佇列<br/>最多 5 萬筆"]
    Queue --> Writer["背景寫入<br/>每秒或滿 5,000 筆"]
    Writer --> Influx[("InfluxDB 3")]
    Writer -- "失敗" --> Retry["保留並重試<br/>間隔逐漸拉長到 30 秒"]
    Retry --> Writer
```

- 發送流程只把資料放進佇列，不等待寫入，所以 InfluxDB 變慢或停掉都不影響模擬與發送。
- 佇列滿了會丟棄最舊的資料，並記錄丟棄的筆數。以 6 台範例設備計算，每 5 秒發送約可撐 1.9 小時，每秒發送約 23 分鐘。
- 網站正常關閉時，最多等 5 秒把佇列寫完。異常關閉會遺失還沒寫入的資料。
- 停止發送的設備不會產生數據。
- InfluxDB 拒絕的內容（例如型別不符）不會重試，只記錄錯誤，避免擋住後面的資料。

### 資料表

三張表共同的欄位：

| 欄位 | 種類 | 說明 |
|---|---|---|
| `time` | 時間 | 這次資料產生的時間（UTC） |
| `source_id` | tag | 設備 Id |
| `source_name` | tag | 當時的設備名稱 |
| `published` | field | MQTT 是否發送成功 |

InfluxDB 用時間加上所有 tag 判斷是不是同一筆，其他數值都是 field。**tag 在建立資料表後不能再修改**，所以要先決定好。

| 資料表 | 其他欄位 |
|---|---|
| `itri_telemetry` | `operating_mode`、`operating_status`、`alarm_status`、`part_count`、`runtime_seconds`、`operation_seconds`、`cycle_seconds`、`program`、`is_connected` |
| `energy_telemetry` | `voltage`、`current_ma`、`power_w`、`power_factor`、`total_energy_kwh`、`frequency` |
| `plc_telemetry` | `tag_name`（tag，點位名稱）、`value`（數值）、`text`（文字） |

**PLC 每個點位各存一筆，不是一個點位一欄。** 點位由使用者自訂，如果一個點位一欄：

- 兩台 PLC 有同名但型別不同的點位時，後寫入的會被拒絕。這已用 InfluxDB 3.12.4 實際確認。
- 每張表最多 500 欄，多台 PLC 很容易超過。

`Bool` 存成 0 或 1，和數字一樣放在 `value`，才能直接畫圖；`String` 放在 `text`。

### 資料量

用臨時的 InfluxDB 3.12.4 寫入一台 24 個點位的 CNC、每 5 秒一次、共一天的資料：

| 項目 | 結果 |
|---|---|
| 筆數 | 414,720 |
| 占用空間 | 約 35 MB，尚未經過 InfluxDB 的後續壓縮 |
| 查一個點位一天的趨勢 | 0.04 秒 |

照這個比例，一台保留 30 天約 1 GB；改成每秒發送則是 5 倍。

### 查詢與畫面

- 免費版一次查詢的範圍約 72 小時，所以畫面一次最多顯示 72 小時，更早的資料用切換日期的方式查看，最多到 30 天前。
- 資料點太多時依時間取平均，一條線最多約 500 點。平均會讓短暫的尖峰變小，所以同時顯示該區間的最大與最小值。
- 「數據趨勢」頁：選擇設備、數值與時間範圍查看趨勢圖，四種設備都可以查。
- 「生產紀錄」的內容頁加上趨勢圖，並標示警報與暫停的時間。超過 30 天的生產紀錄仍在，但沒有趨勢圖。
- `GET /api/telemetry/{sourceId}/metrics` 列出有資料的數值；`GET /api/telemetry/{sourceId}` 查詢其中一個的趨勢。欄位說明見 [api.md](api.md#設備數據)。
- 沒有設定或連不上 InfluxDB 時，API 回 503，畫面顯示原因，其他功能不受影響。

### 設定

| 設定 | 預設 | 說明 |
|---|---|---|
| `Telemetry:Influx:Url` | 空的 | 例：`http://localhost:8181`。空的代表不記錄 |
| `Telemetry:Influx:Token` | 空的 | 放在 user secrets 或環境變數，不進版控 |
| `Telemetry:Influx:Database` | `device_simulator` | 網站啟動時，不存在就自動建立，保留 30 天。已存在時不會修改它的保留天數 |

- 本機連到共用的 `influxdb-shared`，會用掉 5 個資料庫名額中的 1 個。它的 token 是管理權限，可以存取所有專案的資料。
- Aspire 有設定時把 InfluxDB 列在儀表板並檢查連線；沒有設定時**不會**自動啟動容器，因為這是選用功能。
- 套件使用官方的 `InfluxDB3.Client` 1.10.0。

### 程式位置

新增 `DeviceSimulator.Telemetry` 專案，負責佇列、寫入與查詢。模擬模組只透過 `MqttBrokerManagement` 的介面交出資料，不需要認識 InfluxDB；各模組負責把自己的資料轉成欄位。

## 先不做

| 項目 | 原因 |
|---|---|
| 每小時平均值長期保存 | 需要看超過 30 天的趨勢時再加，不影響現在的設計 |
| 停止發送時也記錄數據 | 沒有發送就沒有這次的資料，要另外定義取樣方式 |
| 匯出 CSV | 等確定要匯出哪些欄位再加 |
| 自動刪除舊的生產紀錄 | 每次生產只有一筆，量很小 |

## 已決定的事

| # | 問題 | 決定 |
|---|---|---|
| 1 | CNC 怎樣算一次生產？ | 從開始加工到回到待機，中間可以有很多件 |
| 2 | 刪除設備後，生產紀錄要保留嗎？ | 保留 |
| 3 | 設備數據保留多久？ | 30 天 |
| 4 | 部署環境也要記錄設備數據嗎？ | 先不記錄。先在本機使用，確認有需要再加到 `docker-compose.yml` |
