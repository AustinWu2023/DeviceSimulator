# 資料庫設計

EF Core 的程式在 `DeviceSimulator.Persistence/`。

## 摘要

| 項目 | 內容 |
|---|---|
| 資料庫名稱 | **`device_simulator`** |
| 資料庫 | PostgreSQL 17（用到「空值也視為重複」的唯一索引，最低需要 15） |
| 存取方式 | EF Core 10，Code First + Migration |
| 資料表 | 11 張：MQTT 連線 1、ITRI 2、電流環 1、PLC 3、生產紀錄 2、帳號 1、系統 1 |
| 初始資料 | 第一次啟動時自動建立預設帳號與範例設備，設備預設不發送 |

名稱和專案一致，用小寫加底線是因為 PostgreSQL 會把沒加引號的名稱轉成小寫。環境用不同的伺服器或資料庫區分，例如測試用 `device_simulator_test`。

## ER Model

![ER Model：mqtt_brokers 被 itri_devices、energy_meters、plcs 使用；itri_devices 有多筆 itri_alarm_logs；plcs 有多筆 plc_tags，CNC 類別另有一筆 cnc_states；seed_histories 獨立存在](images/database-erd.png)

型別後面有 `?` 代表可以是空值。虛線是可以不指定的關聯：沒有指定 MQTT 連線時，使用設定檔的系統預設連線。

| 關聯 | 數量 | 刪除時 |
|---|---|---|
| `mqtt_brokers` → 三種設備 | 一對多，可不指定 | 還有設備使用時不可刪除 |
| `itri_devices` → `itri_alarm_logs` | 一對多 | 一併刪除 |
| `plcs` → `plc_tags` | 一對多 | 一併刪除 |
| `plcs` → `cnc_states` | 一對零或一，只有 CNC 類別才有 | 一併刪除 |

生產紀錄的兩張表（`production_runs`、`production_run_events`）不在上圖，欄位、索引與 ER 圖見 [production-history-design.md](production-history-design.md)。帳號 `users` 和其他表沒有關聯，見 [authentication-design.md](authentication-design.md#er-model)。

## 設計重點

**三種設備各自一張表，不合併成一張。** 欄位差異大，合併後會有很多空欄位；分開也符合現在各模組獨立、可以單獨移除的架構。

**系統預設連線不存進資料庫。** 它由設定檔管理，所以設備的 `broker_id` 用空值代表，不能直接存現在程式裡的 `Guid.Empty`，否則會違反外來鍵。

**Topic 不可重複，由資料庫和程式一起把關。** 每張設備表對 `(broker_id, topic_prefix, name)` 建立唯一索引，空值也視為相同，所以預設連線內也不能重複。資料庫只能檢查同一張表，跨種類的重複仍由 `TopicRegistry` 檢查。

**列舉存成文字。** 直接查資料庫就看得懂，調整列舉順序也不會讓舊資料錯亂；但改列舉名稱時要一併寫 Migration。

**時間一律存 UTC。** Npgsql 寫入 `timestamptz` 時只接受 UTC，存檔前要先轉換。ITRI 警報字串裡的時間是台灣時間，匯入時要換算。

**密碼加密後才存。** 用 ASP.NET Core Data Protection 加密，金鑰放在 `data/keys`。金鑰遺失就要重新輸入密碼，備份時要和資料庫一起保存、分開存放。

### 不放進資料庫的資料

| 資料 | 原因 |
|---|---|
| 每次發送的數值、電流曲線 | 量大且持續增加，放 InfluxDB 3（選用），見 [production-history-design.md](production-history-design.md#第二階段設備數據) |
| 可觸發的警報清單、各廠牌範例點位 | 屬於程式規則，跟著版本走 |
| MQTT 連線狀態、最近一次發送結果 | 只有執行中才有意義 |

## 資料表

### `mqtt_brokers`：MQTT 連線

使用者新增的 MQTT 連線。系統預設連線仍由設定檔管理，不存在這裡。

| 欄位 | 型別 | 鍵 | 可空 | 說明 |
|---|---|---|---|---|
| `id` | `uuid` | PK |  | 沿用現有的 Guid |
| `name` | `varchar(50)` |  |  | 連線名稱 |
| `name_key` | `varchar(50)` | UK |  | 由資料庫自動產生的小寫名稱，讓名稱不分大小寫都不可重複 |
| `host` | `varchar(255)` |  |  | 主機名稱或 IP |
| `port` | `integer` |  |  | 1～65535 |
| `username` | `varchar(255)` |  | 是 | 帳號 |
| `password_encrypted` | `text` |  | 是 | 加密後的密碼，不存明文 |
| `use_tls` | `boolean` |  |  | 是否使用 TLS |
| `allow_untrusted_certificate` | `boolean` |  |  | TLS 時不驗證伺服器憑證 |
| `default_topic_prefix` | `varchar(500)` |  |  | 新增設備時預設帶入的前綴 |
| `created_at` | `timestamptz` |  |  | 建立時間（UTC） |
| `updated_at` | `timestamptz` |  |  | 最後存檔時間（UTC） |

### `itri_devices`：ITRI 設備

ITRI CNC 設備的設定與目前狀態。

| 欄位 | 型別 | 鍵 | 可空 | 說明 |
|---|---|---|---|---|
| `id` | `uuid` | PK |  | 沿用現有的 Guid |
| `broker_id` | `uuid` | FK | 是 | 使用的 MQTT 連線；空值代表系統預設連線（設定檔）（→ `mqtt_brokers.id`） |
| `name` | `varchar(100)` |  |  | 設備名稱，也是 Topic 的最後一層 |
| `topic_prefix` | `varchar(500)` |  |  | Topic 前綴，可為空字串 |
| `interval_ms` | `integer` |  |  | 發送間隔（毫秒），1000～3600000 |
| `state` | `varchar(20)` |  |  | Idle、Running、Paused |
| `publish_enabled` | `boolean` |  |  | 是否發送（關閉等於機台關機） |
| `part_count` | `integer` |  |  | 上次存檔時的件數 |
| `runtime` | `interval` |  |  | 累計開機時間 |
| `operation_time` | `interval` |  |  | 累積加工時間 |
| `program` | `varchar(50)` |  | 是 | 加工程式名稱 |
| `active_alarm_code` | `varchar(20)` |  | 是 | 發生中的警報碼；空值代表沒有警報 |
| `created_at` | `timestamptz` |  |  | 建立時間（UTC） |
| `updated_at` | `timestamptz` |  |  | 最後存檔時間（UTC） |

### `itri_alarm_logs`：ITRI 警報紀錄

每次觸發警報新增一筆。目前是一個組合字串且只保留 10 筆，拆成資料表後可以查詢歷史。

| 欄位 | 型別 | 鍵 | 可空 | 說明 |
|---|---|---|---|---|
| `id` | `bigint` | PK |  | 自動編號 |
| `device_id` | `uuid` | FK |  | 所屬設備，設備刪除時一併刪除（→ `itri_devices.id`） |
| `alarm_code` | `varchar(20)` |  |  | 警報碼，例：2003 |
| `level` | `varchar(10)` |  |  | Ex、Ps、Ot |
| `message` | `varchar(200)` |  |  | 發生當時的訊息，之後修改警報清單也不影響紀錄 |
| `raised_at` | `timestamptz` |  |  | 發生時間（UTC） |

### `energy_meters`：電流環

電流環的設定、用電狀態與累計用電量。

| 欄位 | 型別 | 鍵 | 可空 | 說明 |
|---|---|---|---|---|
| `id` | `uuid` | PK |  | 沿用現有的 Guid |
| `broker_id` | `uuid` | FK | 是 | 使用的 MQTT 連線；空值代表系統預設連線（設定檔）（→ `mqtt_brokers.id`） |
| `name` | `varchar(100)` |  |  | 電流環名稱，也是 Topic 的最後一層 |
| `topic_prefix` | `varchar(500)` |  |  | Topic 前綴，可為空字串 |
| `interval_ms` | `integer` |  |  | 發送間隔（毫秒），1000～3600000 |
| `voltage` | `double precision` |  |  | 電壓（V），100～440 |
| `running_current` | `double precision` |  |  | 運轉電流（A） |
| `standby_current` | `double precision` |  |  | 待機電流（A），不超過運轉電流 |
| `reversed` | `boolean` |  |  | 是否反接 |
| `state` | `varchar(20)` |  |  | Off、Standby、Running |
| `publish_enabled` | `boolean` |  |  | 是否發送 |
| `total_energy` | `double precision` |  |  | 上次存檔時的累計用電量（kWh） |
| `created_at` | `timestamptz` |  |  | 建立時間（UTC） |
| `updated_at` | `timestamptz` |  |  | 最後存檔時間（UTC） |

### `plcs`：PLC 與 CNC

PLC 與 CNC 控制器，用 `category` 區分廠牌。

| 欄位 | 型別 | 鍵 | 可空 | 說明 |
|---|---|---|---|---|
| `id` | `uuid` | PK |  | 沿用現有的 Guid |
| `broker_id` | `uuid` | FK | 是 | 使用的 MQTT 連線；空值代表系統預設連線（設定檔）（→ `mqtt_brokers.id`） |
| `name` | `varchar(100)` |  |  | PLC 名稱，也是 Topic 的最後一層 |
| `topic_prefix` | `varchar(500)` |  |  | Topic 前綴，可為空字串 |
| `interval_ms` | `integer` |  |  | 發送間隔（毫秒），1000～3600000 |
| `category` | `varchar(30)` |  |  | Generic、Fanuc、Mazak、S7 等，新增後不可變更 |
| `running` | `boolean` |  |  | true 為 RUN，false 為 STOP |
| `publish_enabled` | `boolean` |  |  | 是否發送 |
| `created_at` | `timestamptz` |  |  | 建立時間（UTC） |
| `updated_at` | `timestamptz` |  |  | 最後存檔時間（UTC） |

### `plc_tags`：PLC 點位

每台 PLC 的點位設定與目前的值，最多 200 個。

| 欄位 | 型別 | 鍵 | 可空 | 說明 |
|---|---|---|---|---|
| `id` | `bigint` | PK |  | 自動編號 |
| `plc_id` | `uuid` | FK、UK |  | 所屬 PLC，PLC 刪除時一併刪除（→ `plcs.id`） |
| `name` | `varchar(100)` | UK |  | 點位名稱，同一台 PLC 內不可重複（區分大小寫） |
| `sort_order` | `integer` |  |  | 顯示與發送的順序 |
| `address` | `varchar(50)` |  |  | 位址，可為空字串 |
| `data_type` | `varchar(20)` |  |  | Bool、Int16、Int32、Real、String |
| `mode` | `varchar(20)` |  |  | Fixed、Increment、Random、Toggle、Linked |
| `initial_value` | `varchar(200)` |  |  | 固定值或起始值 |
| `min_value` | `numeric` |  |  | 下限 |
| `max_value` | `numeric` |  |  | 上限 |
| `step_value` | `numeric` |  |  | 遞增量 |
| `signal` | `varchar(30)` |  | 是 | 連動的 CNC 資料，只用於 Linked |
| `current_value` | `varchar(200)` |  | 是 | 上次存檔時的值，重啟後從這裡繼續 |

### `cnc_states`：CNC 加工狀態

CNC 類別才有，與 `plcs` 一對一。

| 欄位 | 型別 | 鍵 | 可空 | 說明 |
|---|---|---|---|---|
| `plc_id` | `uuid` | PK、FK |  | 所屬 PLC，同時是主鍵（→ `plcs.id`） |
| `state` | `varchar(20)` |  |  | Idle、Machining、FeedHold、Alarm、EmergencyStop |
| `cycle_seconds` | `double precision` |  |  | 目前循環已執行的秒數 |
| `operation_seconds` | `double precision` |  |  | 累計加工秒數 |
| `part_count` | `integer` |  |  | 加工件數 |
| `alarm_code` | `varchar(30)` |  | 是 | 發生中的警報代號 |

### `seed_histories`：初始資料紀錄

記錄哪些初始資料已經執行過，避免使用者刪掉範例後，重啟又被加回來。

| 欄位 | 型別 | 鍵 | 可空 | 說明 |
|---|---|---|---|---|
| `key` | `varchar(100)` | PK |  | demo-v1、json-import、accounts-v1 |
| `applied_at` | `timestamptz` |  |  | 執行時間（UTC） |

### 索引與限制

| 資料表 | 內容 | 用途 |
|---|---|---|
| `mqtt_brokers` | 唯一：`name_key` | 名稱不分大小寫不可重複 |
| `mqtt_brokers` | 檢查：`port` 介於 1～65535 | 擋下不合理的值 |
| `itri_devices`、`energy_meters`、`plcs` | 唯一：`(broker_id, topic_prefix, name)`，空值視為相同 | Topic 不可重複，也用來查詢某連線的設備 |
| `itri_alarm_logs` | 一般：`(device_id, raised_at DESC)` | 查詢某台設備最近的警報 |
| `plc_tags` | 唯一：`(plc_id, name)` | 點位名稱不可重複 |

其他規則（間隔範圍、電流大小、位址格式、位址不可重複等）仍由各設備類別檢查，不在資料庫重複一份。

## Code First

EF Core 只在 `DeviceSimulator.Persistence` 使用，實作 MQTT 連線與各模組共用的 `IDefinitionStore<T>`（載入、儲存、刪除）。模擬模組不需要認識 EF Core。

```text
Plc（業務規則） ⇄ PlcDefinition（存檔格式） ⇄ PlcEntity（資料表） ⇄ PostgreSQL
```

- 設備類別（`Device`、`Plc` 等）與資料表類別都是充血模型：屬性不開放外部修改，只能透過自己的方法改變。例如點位的新增、修改、刪除由 `PlcEntity` 處理，警報不重複寫入由 `ItriDeviceEntity` 處理。
- 只儲存有改變的設備，不是每次存全部。失敗的項目由 Manager 記住，下次存檔時補上。

```text
DeviceSimulator.Persistence/
├─ SimulatorDbContext.cs
├─ Entities/          # 資料表對應的類別
├─ Configurations/    # 每張表一個 IEntityTypeConfiguration
├─ Migrations/        # 由工具產生，要進版控
├─ Stores/            # 存檔介面的實作，共用流程在 EfStore
├─ Accounts/          # 登入與帳號管理
└─ Seeding/           # 更新資料表、預設帳號、JSON 匯入、範例設備
```

| 套件 | 版本 |
|---|---|
| `Npgsql.EntityFrameworkCore.PostgreSQL` | 10.0.4 |
| `Microsoft.EntityFrameworkCore.Design` | 10.0.16 |
| `EFCore.NamingConventions`（自動轉成小寫底線） | 10.0.1 |

EF Core 11 已推出，但專案使用 .NET 10，所以選 10。

### 共用的基底類別

分成兩層，只有真的有相同欄位的資料表才繼承：

```mermaid
classDiagram
    class BaseEntity {
        <<abstract>>
        Guid Id
        DateTimeOffset CreatedAt
        DateTimeOffset UpdatedAt
    }
    class SourceEntity {
        <<abstract>>
        Guid? BrokerId
        string Name
        string TopicPrefix
        int IntervalMs
        bool PublishEnabled
    }
    BaseEntity <|-- MqttBrokerEntity
    BaseEntity <|-- UserEntity
    BaseEntity <|-- SourceEntity
    SourceEntity <|-- ItriDeviceEntity
    SourceEntity <|-- EnergyMeterEntity
    SourceEntity <|-- PlcEntity
```

| 不繼承的資料表 | 原因 |
|---|---|
| `itri_alarm_logs` | 寫入後不再修改，不需要 `updated_at`；主鍵是自動編號 |
| `plc_tags` | 跟著 PLC 一起存檔，時間看 `plcs` 即可；主鍵是自動編號 |
| `cnc_states` | 主鍵就是 `plc_id`，沒有自己的 `id` |
| `seed_histories` | 主鍵是文字，只有一個時間 |
| `production_runs` | 開始時間就是建立時間，不需要 `created_at` |
| `production_run_events` | 寫入後不再修改；主鍵是生產紀錄 Id 加順序 |

- 基底類別只用來共用 C# 程式碼，資料庫不會多出資料表。**不要替它們建立 `DbSet` 或呼叫 `modelBuilder.Entity<BaseEntity>()`**，否則 EF Core 會把子類別合併到同一張表。
- `UpdatedAt` 在 `SaveChanges` 時自動填入。`ExecuteUpdate` 不會經過這裡，使用時要自己設定。
- 點位或 CNC 狀態改變時，`plcs.updated_at` 也會更新。
- `CreatedAt` 由設備類別提供，匯入 JSON 時才能保留原本的建立時間。
- 資料表類別只處理資料怎麼存，模擬的業務規則寫在 `Device`、`Plc` 等設備類別。

三種設備共用的設定：

```csharp
// Configurations/SourceConfiguration.cs
e.HasOne<MqttBrokerEntity>().WithMany().HasForeignKey(x => x.BrokerId).OnDelete(DeleteBehavior.Restrict);
e.HasIndex(x => new { x.BrokerId, x.TopicPrefix, x.Name }).IsUnique().AreNullsDistinct(false); // 空值（預設連線）也視為相同
```

修改資料表的流程：

```bash
dotnet tool restore
dotnet ef migrations add AddSomething --project DeviceSimulator.Persistence
```

網站啟動時會自動套用。忘記產生 Migration 時，測試會失敗。

## 啟動流程與初始資料

```mermaid
flowchart TD
    Start["啟動"] --> Migrate["套用 Migration<br/>建立或更新資料表"]
    Migrate --> Accounts["還沒建立過帳號時<br/>建立 admin、engineer<br/>記錄 accounts-v1"]
    Accounts --> Any{"有匯入或範例<br/>設備的紀錄？"}
    Any -- "有" --> Load["載入設備，開始模擬"]
    Any -- "沒有" --> Data{"已有設備<br/>或連線？"}
    Data -- "有" --> Load
    Data -- "沒有" --> Json{"有舊的<br/>JSON 存檔？"}
    Json -- "有" --> Import["匯入 JSON，原檔改名保留<br/>記錄 json-import"]
    Json -- "沒有" --> Enabled{"開啟<br/>範例資料？"}
    Enabled -- "是" --> Seed["建立範例設備<br/>記錄 demo-v1"]
    Enabled -- "否" --> Load
    Import --> Load
    Seed --> Load
```

- **已經在用的人**：自動匯入原本的 JSON，設備 Id、件數與用電量不變，不會加入範例。
- **第一次使用的人**：直接看到範例設備。
- **預設帳號和設備分開判斷**：已經在用的資料庫更新後也會建立帳號，之後刪除就不會再出現。
- **刪掉範例後重啟**：不會再加回來，因為 `seed_histories` 已有紀錄。
- 匯入或建立範例和寫入紀錄在同一個交易中，中途失敗會全部取消，下次啟動再試。JSON 檔等交易成功後才改名。
- JSON 中有內容不正確的項目（格式錯誤、Topic 重複、連線不存在等）時，只略過那一筆並記錄錯誤，原始檔案都會保留。

不使用 EF Core 的 `HasData`：它會把範例寫進 Migration，使用者修改或刪除後，之後的 Migration 可能再改到那些資料。

### 範例設備

都使用系統預設連線，Topic 以 `demo/` 開頭，和正式資料分開。

| 種類 | 名稱 | Topic | 初始狀態 |
|---|---|---|---|
| ITRI | `Demo-CNC-01` | `demo/line1/Demo-CNC-01` | 待機 |
| ITRI | `Demo-CNC-02` | `demo/line1/Demo-CNC-02` | 暫停，件數 120，有 2 筆警報紀錄 |
| 電流環 | `demo-meter-01` | `demo/line1/finder/demo-meter-01` | 運轉，220 V、10 A |
| 電流環 | `demo-meter-02` | `demo/line1/finder/demo-meter-02` | 待機 |
| CNC | `demo-fanuc-01` | `demo/line1/plc/demo-fanuc-01` | FANUC，加工中 |
| PLC | `demo-s7-01` | `demo/line1/plc/demo-s7-01` | SIMATIC S7，RUN |

- **全部預設不發送**（`publish_enabled = false`）。[部署規則](deploy.md#給-ai-的規則)不允許自行把模擬資料送到共用的 Broker，使用者在畫面上開啟後才會發送。
- 點位直接取自 `PlcManager.DefaultTagsOf`，不另外維護一份。
- 用各設備自己的方法操作出想要的狀態（`DemoData.cs`），資料才會符合業務規則。
- 用設定 `Database:SeedDemoData` 控制，預設開啟。

## 執行時的行為

| 情況 | 行為 |
|---|---|
| 啟動時連不上資料庫 | 等待 30 秒，仍連不上就停止啟動並記錄錯誤 |
| 執行中資料庫中斷 | 模擬與發送繼續；失敗的新增、修改、刪除在恢復後約 30 秒內補上 |
| 金鑰遺失 | 只有 MQTT 密碼要重新輸入，其他設定不受影響 |
| 存檔時機 | 操作時立即存檔、每 30 秒定期存檔、關閉時完整存檔 |

**仍然只能執行單一實例**：設備狀態在記憶體中，改用資料庫不會改變這一點。

存檔在 Manager 的鎖內執行，資料庫沒有回應時，畫面與發送會跟著等，所以連線與指令逾時各設為 5 秒。
