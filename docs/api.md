# REST API 與 MQTT 訊息格式

## REST API（FastEndpoints）

- 與 Web UI 共用同一份資料，在畫面或 API 操作的結果會即時同步。
- 除了 `/api/auth/login`，都要先登入。沒有登入回 `401`，沒有權限回 `403`，不會轉址。各角色能用的 API 見[權限表](authentication-design.md#api)。
- 登入使用 Cookie，用 curl 呼叫時：

  ```bash
  curl -c cookie.txt -H "Content-Type: application/json" \
    -d '{"username":"engineer","password":"<密碼>"}' http://<host>:<port>/api/auth/login
  curl -b cookie.txt http://<host>:<port>/api/devices
  ```

  閒置 8 小時後要重新登入。`cookie.txt` 等同已登入的身分，用完請刪除。下方的範例為了簡短，省略了 `-b cookie.txt`。
- Swagger 文件：`http://<host>:<port>/swagger`（每個欄位都有說明，可直接在頁面上試打）。
- 錯誤回應格式為 RFC 7807 Problem Details：驗證失敗回 400（`detail` 為錯誤訊息），找不到資源回 404。

### 登入

| 方法 | 路徑 | 說明 |
|---|---|---|
| POST | `/api/auth/login` | 登入，帶 `username`、`password`、`remember`（選填，`true` 保留 30 天）。失敗回 401，`detail` 為原因；連續錯 5 次鎖定 15 分鐘 |
| POST | `/api/auth/logout` | 登出，回 204 |
| GET | `/api/auth/me` | 目前登入的帳號：`username`、`displayName`、`role`、`mustChangePassword` |
| POST | `/api/auth/change-password` | 修改自己的密碼，帶 `currentPassword`、`newPassword`（至少 8 個字元，不能和帳號或目前的密碼相同），回 204。其他裝置要重新登入 |

`mustChangePassword` 為 `true` 時，要先修改密碼，在那之前其他 API 都回 403。

### 帳號管理

只有管理員可以使用。

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/api/users` | 列出所有帳號 |
| POST | `/api/users` | 新增帳號，帶 `username`、`displayName`、`role`（`Admin` 或 `Engineer`，預設 `Engineer`），回 201 |
| PUT | `/api/users/{id}` | 修改 `displayName`、`role`，不帶的維持原值。改變角色後對方要重新登入 |
| DELETE | `/api/users/{id}` | 刪除帳號，回 204 |
| POST | `/api/users/{id}/reset-password` | 重設密碼 |
| POST | `/api/users/{id}/enable`、`/disable` | 啟用、停用 |
| POST | `/api/users/{id}/unlock` | 解除鎖定 |

- 新增與重設密碼的回應是 `{ "user": …, "password": "…" }`，密碼由系統產生，**只回傳這一次**，對方登入後必須修改。
- 不能停用或刪除自己，也不能停用、刪除或降級最後一個可用的管理員，都回 400。

### 服務狀態

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/api/status` | 各 MQTT 連線狀態、ITRI 設備總數與生產中台數、電流環總數（`currentLoopCount`）、PLC 總數（`plcCount`，含 CNC）、新增 ITRI 設備的預設發送間隔 |
| GET | `/health` | 健康檢查，正常時回 200 與純文字 `Healthy` |
| GET | `/alive` | 同上，只確認服務還在執行 |

`/health` 與 `/alive` 只在 Development 環境開放（dev 部署也是），其他環境回 404，也不會列在 Swagger。兩者只代表網站有回應，**不包含 MQTT 是否連線**，要確認連線請用 `/api/status`（需要登入）。`/health` 與 `/alive` 不用登入。

### ITRI 設備

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/api/devices` | 列出所有設備 |
| GET | `/api/devices/{id}` | 取得單一設備（含最近一次發送的訊息 `lastMessages`） |
| POST | `/api/devices` | 新增設備，回 201 |
| PUT | `/api/devices/{id}` | 編輯設備（不帶的欄位維持原值；生產狀態與 PartCount 不受影響） |
| DELETE | `/api/devices/{id}` | 刪除設備，回 204 |
| POST | `/api/devices/{id}/start` | 開始 / 繼續生產（已停止發送時不做任何事） |
| POST | `/api/devices/{id}/pause` | 暫停生產 |
| POST | `/api/devices/{id}/stop` | 生產結束（PartCount 歸零） |
| POST | `/api/devices/{id}/alarm` | 觸發警報，帶 `code`（見下表）；生產不會停止，已停止發送時不做任何事 |
| POST | `/api/devices/{id}/clear-alarm` | 解除警報 |
| POST | `/api/devices/{id}/disable` | 停止發送（模擬關機：送出 `IsConnected = false` 後不再發送，生產中會先暫停） |
| POST | `/api/devices/{id}/enable` | 開啟發送 |

新增 / 編輯的欄位（全部可省略）：

| 欄位 | 說明 |
|---|---|
| `name` | 設備名稱，不可包含 `/ + #`，最多 100 字；新增時留空會自動命名為 `Mock-CNC-xx` |
| `brokerId` | MQTT 連線 Id，不帶則使用預設連線（`00000000-0000-0000-0000-000000000000`） |
| `topicPrefix` | Topic 前綴，不可包含 `+ #`；新增時不帶則使用該連線的預設前綴，傳空字串代表不加前綴 |
| `intervalSeconds` | 發送間隔（秒），1～3600；新增時不帶則使用設定檔的預設值 |

同一個 MQTT 連線內 Topic（前綴 + 名稱）不可重複，不同連線可以使用相同 Topic。ITRI 設備、電流環、CNC 與 PLC 之間也會檢查，以實際發送的完整 Topic 比對。

可觸發的警報，警報碼與訊息為自訂的範例：

| `code` | 等級 | 訊息 |
|---|---|---|
| `2001` | EX 外部警報 | DOOR OPEN |
| `2002` | EX 外部警報 | COOLANT LEVEL LOW |
| `2003` | EX 外部警報 | SPINDLE OVERHEAT |
| `2004` | EX 外部警報 | LUBRICATION PRESSURE LOW |
| `3001` | PS 程式警報 | 找不到加工程式 |
| `3002` | PS 程式警報 | 刀具編號不存在 |
| `4001` | OT 超程警報 | X 軸超出正向行程 |
| `4002` | OT 超程警報 | X 軸超出負向行程 |

每台設備同時只有一個警報，已有警報時再觸發會換成新的。回應的 `activeAlarm` 是發生中的警報，沒有時為 null。

### 電流環

> 舊網址 `/api/current-loops/...` 仍可呼叫，與 `/api/power-analyzers/...` 是同一組 API（伺服器內部改寫，不轉址），新的呼叫端請使用 `/api/power-analyzers`。回應欄位名稱不變。

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/api/power-analyzers` | 列出所有電流環 |
| GET | `/api/power-analyzers/{id}` | 取得單一電流環（含最近一次發送的訊息 `lastMessage`） |
| POST | `/api/power-analyzers` | 新增電流環，回 201 |
| PUT | `/api/power-analyzers/{id}` | 編輯電流環（不帶的欄位維持原值；用電狀態與累計用電量不受影響） |
| DELETE | `/api/power-analyzers/{id}` | 刪除電流環，回 204 |
| POST | `/api/power-analyzers/{id}/run`、`/standby`、`/off` | 切換為運轉、待機、停機 |
| POST | `/api/power-analyzers/{id}/disable`、`/enable` | 停止、開啟發送（模擬電表斷線；斷線期間累計用電量仍會變動） |

新增 / 編輯的欄位（全部可省略）：

| 欄位 | 說明 |
|---|---|
| `name` | 電流環名稱；新增時留空會自動命名為 `meter-xx` |
| `brokerId` | MQTT 連線 Id，不帶則使用預設連線 |
| `topicPrefix` | Topic 前綴；新增時不帶則由連線的預設前綴推算：在後面加上 `/finder` |
| `intervalSeconds` | 發送間隔（秒），1～3600，預設 3 |
| `voltage` | 標稱電壓（V），100～440，預設 220 |
| `runningCurrent`、`standbyCurrent` | 運轉時的最大電流、待機電流（A），預設 10、1.5；運轉電流上限 100，待機電流不可超過運轉電流 |
| `reversed` | 是否反接，預設 false |
| `initialEnergy` | 起始累計用電量（kWh），預設 0，只有新增時可設定 |

### PLC

CNC（FANUC、Mazak、SINUMERIK、三菱 M80 / M800）也使用這組 API，網頁才分成 CNC 與 PLC 兩頁。

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/api/plcs` | 列出所有 PLC 與 CNC，以 `category` 區分 |
| GET | `/api/plcs/{id}` | 取得單一 PLC（含點位目前的值 `values` 與最近一次發送的訊息 `lastMessage`） |
| POST | `/api/plcs` | 新增 PLC，回 201 |
| PUT | `/api/plcs/{id}` | 編輯 PLC（不帶的欄位維持原值；`tags` 有帶時會**整組取代**） |
| DELETE | `/api/plcs/{id}` | 刪除 PLC，回 204 |
| POST | `/api/plcs/{id}/run`、`/stop` | 切換為 RUN、STOP（STOP 時點位的值不再變化，仍持續發送） |
| POST | `/api/plcs/{id}/cnc-state` | 切換 CNC 的加工狀態，body 為 `{"state":"Alarm","alarmCode":"SP9001"}`；可用 `Idle` 待機、`Machining` 加工中、`FeedHold` 進給保持、`Alarm` 警報、`EmergencyStop` 緊急停止。`alarmCode` 只用於 `Alarm`，不帶時使用第一種，可用的代號見下方。不是 CNC 的類別或代號不正確回 400 |
| POST | `/api/plcs/{id}/disable`、`/enable` | 停止、開啟發送（模擬通訊中斷；RUN 中的點位仍會繼續變化） |

新增 / 編輯的欄位（全部可省略）：

| 欄位 | 說明 |
|---|---|
| `name` | PLC 名稱；新增時留空會自動命名為 `plc-xx` |
| `category` | 類別：`Generic` 通用（預設）、`S7`、`Melsec` 三菱 MELSEC、`Sysmac` 歐姆龍 SYSMAC（以上為 PLC）、`Fanuc`、`Mazak`、`Sinumerik`、`MitsubishiCnc` 三菱 M80 / M800（以上為 CNC）；新增後不可變更 |
| `brokerId` | MQTT 連線 Id，不帶則使用預設連線 |
| `topicPrefix` | Topic 前綴；新增時不帶則由連線的預設前綴推算：在後面加上 `/plc` |
| `intervalSeconds` | 發送間隔（秒），1～3600，預設 1；點位的值也是每個間隔變化一次 |
| `tags` | 點位清單，1～200 個；新增時不帶則使用該類別的範例點位（通用 4 個；S7、MELSEC、SYSMAC 各 8 個；FANUC 24 個、Mazak 20 個、SINUMERIK 20 個、三菱 M80 / M800 23 個） |

`tags` 每個點位的欄位：

| 欄位 | 說明 |
|---|---|
| `name` | 必填，同一台 PLC 內不可重複 |
| `address` | 位址，可省略，有填時不可重複。通用、Mazak、SINUMERIK、三菱 M80 / M800 只是標示，不檢查格式（例：`D100`、`DB1.DBW0`）；FANUC 須為 PMC 位址，`Bool` 要指定位元（例：`F0.7`），其他型別不可指定（例：`D100`）；S7、MELSEC、SYSMAC 的格式須與型別相符，見下方 |
| `dataType` | `Bool`、`Int16`（預設）、`Int32`、`Real`、`String` |
| `mode` | `Fixed` 固定（預設）、`Increment` 遞增、`Random` 隨機、`Toggle` 切換、`Linked` 連動 CNC 資料（僅 CNC 類別）。`Bool` 可用固定、切換、隨機；數值可用固定、遞增、隨機；`String` 只能固定 |
| `initialValue` | 固定值或起始值，**一律用字串**，例：`"100"`、`"true"`；隨機時不使用 |
| `min`、`max` | 數值遞增與隨機的上下限（包含），預設 0、100 |
| `step` | 遞增量，預設 1，可為負數；超出上下限時從另一端重新開始 |
| `signal` | 連動的 CNC 資料，`mode` 為 `Linked` 時必填；`dataType` 由它決定，不需要帶 |

S7 的位址格式（開頭的 `%` 可省略，區域為 `I`、`Q`、`M` 或 `DBn`）：

| 型別 | 寬度 | 例 |
|---|---|---|
| Bool | 位元 | `M0.0`、`DB1.DBX0.0` |
| Int16 | W（2 位元組） | `MW20`、`DB1.DBW2` |
| Int32、Real | D（4 位元組） | `MD20`、`DB1.DBD4` |
| String | B，填起始位元組 | `DB1.DBB10` |

MELSEC 的裝置格式：

| 型別 | 格式 | 例 |
|---|---|---|
| Bool | 位元裝置 `X`、`Y`、`B`、`SB`（十六進位），`M`、`L`、`F`、`V`、`S`、`SM`（十進位） | `M0`、`X1A` |
| Bool | 字裝置加上位元 0～F | `D100.0`、`D100.F` |
| 其他 | 字裝置 `D`、`R`、`ZR`、`SD`（十進位），`W`、`SW`（十六進位）；Int32、Real、String 填起始編號 | `D100`、`W1A` |

FX 系列的 `X`、`Y` 是八進位，這裡不區分機種，因此不會擋下 `X8` 這類 FX 不存在的編號。計時器、計數器與 `K4M0` 這類位數指定不支援。

SYSMAC 的位址格式（開頭的 `%` 可省略，區域為 CIO（可省略）、`W`、`H`、`A`、`D`、`E`）：

| 型別 | 格式 | 例 |
|---|---|---|
| Bool | 字編號加上位元 00～15 | `0.00`、`W0.00`、`D100.08` |
| 其他 | 字編號；Int32、Real、String 填起始編號 | `D100`、`E0_100` |

NJ / NX 以變數名稱存取時，位址留空、把變數名稱填在 `name`。計時器與計數器不支援。

以上都不檢查編號是否超出機種範圍，也不檢查位址範圍是否互相重疊。

`signal` 可用的值：

| `signal` | 型別 | 說明 |
|---|---|---|
| `AutoOperation` | Bool | 自動運轉中（OP），進給保持與加工中發生警報時仍為 true；三菱的伺服警報（`S03`）會變成 false |
| `CycleStart` | Bool | 循環啟動中（STL） |
| `FeedHold` | Bool | 進給保持中（SPL） |
| `ServoReady` | Bool | 伺服準備完成（SA），緊急停止與三菱的伺服警報（`S03`）時為 false |
| `Alarm` | Bool | 警報中（AL） |
| `EmergencyStop` | Bool | 緊急停止（\*ESP），負邏輯：true 為正常 |
| `RunStatus` | String | 運轉狀態。FANUC：STRT、HOLD、STOP、`****`（重置）、EMG；Mazak：ACTIVE、FEED_HOLD、STOPPED、READY；SINUMERIK：in progress、stopped、aborted；三菱：AUT、HLD、BST（單節停止）、RDY、EMG |
| `ProgramName` | String | 加工程式名稱，固定為 `O1001`（FANUC）、`1001`（Mazak）、`PART_1001.MPF`（SINUMERIK）、`1001`（三菱） |
| `ToolNumber` | Int32 | 刀具編號 |
| `SpindleSpeed` | Int16 | 主軸實際轉速（rpm） |
| `SpindleLoad` | Real | 主軸負載（%） |
| `FeedRate` | Real | 實際進給速度（mm/min） |
| `AbsoluteX`、`AbsoluteY`、`AbsoluteZ` | Real | 絕對座標（mm） |
| `MachineX`、`MachineY`、`MachineZ` | Real | 機械座標（mm） |
| `PartCount` | Int32 | 加工件數 |
| `CycleTime` | Int32 | 本次循環已加工秒數 |
| `OperationTime` | Int32 | 累計加工秒數 |
| `AlarmType` | String | 警報類別：FANUC 為 SP、OT、PS、SV；Mazak 為 A 操作、B 程式或刀具資料、C 伺服；SINUMERIK 為 NC；三菱為 M01 操作、P 程式、S03 伺服、EMG 緊急停止。沒有警報時為空字串 |
| `AlarmNumber` | Int16 | 警報號碼，沒有警報時為 0；三菱的 EMG 沒有號碼，也是 0 |
| `AlarmMessage` | String | 警報訊息，沒有警報時為空字串 |
| `ControllerMode` | String | 運轉模式，固定為 MEM（FANUC）、AUTOMATIC（Mazak）、AUTO（SINUMERIK）、MEMORY（三菱） |
| `EmergencyStopStatus` | String | 緊急停止文字：ARMED 正常、TRIGGERED 緊急停止 |
| `Condition` | String | 警報狀態文字：NORMAL、FAULT |
| `ProgramStatus` | Int16 | 程式狀態代號，值與 SINUMERIK 的 progStatus 相同：2 停止、3 執行中、5 中止 |
| `ChannelStatus` | Int16 | 通道狀態代號，值與 chanStatus 相同：0 重置、1 執行中、2 中斷 |
| `ChannelAlarm` | Int16 | 通道警報代號，值與 chanAlarm 相同：0 沒有警報、2 會停止加工的警報 |

可觸發的警報（回應的 `activeAlarm` 為發生中的警報，包含 `code`、`number`、`type`、`message`）：

| 廠牌 | `alarmCode` | 訊息 |
|---|---|---|
| FANUC | `SP9001`（預設） | SSPA:01 MOTOR OVERHEAT |
| FANUC | `OT0500` | + OVERTRAVEL (SOFT 1) |
| FANUC | `OT0506` | + OVER TRAVEL ( HARD ) |
| FANUC | `PS0010` | IMPROPER G-CODE |
| FANUC | `SV0401` | IMPROPER V_READY OFF |
| Mazak | `41`（預設） | SPINDLE MALFUNCTION 1 |
| Mazak | `101` | SOFT LIMIT |
| Mazak | `113` | OVER TRAVEL |
| Mazak | `808` | MIS-SET G CODE |
| SINUMERIK | `25201`（預設） | Axis SP1 drive fault |
| SINUMERIK | `10620` | Channel 1: Block N120 axis X at software limit switch + |
| SINUMERIK | `21614` | Channel 1: Axis X hardware limit switch + |
| SINUMERIK | `12080` | Channel 1: Block N120 syntax error in text G991 |
| 三菱 M80 / M800 | `M01 0007`（預設） | S/W stroke end axis exists |
| 三菱 M80 / M800 | `M01 0006` | H/W stroke end axis exists |
| 三菱 M80 / M800 | `P33` | Format error |
| 三菱 M80 / M800 | `S03 0052` | Servo alarm: NR (Excessive error 1) |

Mazak 緊急停止時會自動發生 3 號警報 EMERGENCY STOP，SINUMERIK 為 3000 Emergency stop，三菱為 EMG Emergency stop EXIN，不需要另外觸發。

編輯時，型別、變化方式與 `initialValue` 都沒變，且目前的值仍在上下限內的點位會保留目前的值，其他點位從起始值重新開始。連動的點位一律為 CNC 目前的值，編輯不會中斷加工循環。

### 生產紀錄

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/api/production-runs` | 查詢 ITRI 設備與 CNC 的每次生產，最近開始的在最前面 |
| GET | `/api/production-runs/{id}` | 取得單筆紀錄與期間的事件（`events`） |

只能查詢。刪除設備後紀錄仍保留；進行中的紀錄每 30 秒更新一次數值。怎樣算一次生產見 [production-history-design.md](production-history-design.md#怎樣算一次生產)。

篩選條件（全部可省略）：

| 參數 | 說明 |
|---|---|
| `sourceId` | 設備 Id，已刪除的設備也可以查 |
| `sourceType` | `Itri`、`Cnc` |
| `status` | `Running`、`Paused`、`Finished` |
| `from`、`to` | 開始時間的範圍，包含 `from`、不包含 `to`。使用 ISO 8601，例：`2026-01-01T00:00:00Z`；用 `+08:00` 時，網址中的 `+` 要寫成 `%2B` |
| `page`、`pageSize` | 第幾頁（從 1 開始）、每頁筆數（1～200，預設 50） |

清單回應為 `items`、`total`、`page`、`pageSize`。每筆的 `partCount` 是這次的產量，`activeSeconds` 與 `pausedSeconds` 是加工與暫停的秒數；網站關閉的期間不計入兩者。

### 設備數據

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/api/telemetry/{sourceId}/metrics` | 列出設備在這段時間內有記錄的數值（`key`、`label`、`unit`） |
| GET | `/api/telemetry/{sourceId}` | 查詢一個數值的趨勢，用 `metric` 指定 `key` |

只能查詢，需要設定 InfluxDB（見 [operations.md](operations.md#設定)）；沒有設定或連不上時回 503。

| 參數 | 說明 |
|---|---|
| `metric` | 例：ITRI 的 `part_count`、電流環的 `current_ma`；PLC 與 CNC 的點位為 `tag:點位名稱` |
| `from`、`to` | 時間範圍，包含 `from`、不包含 `to`，最多 72 小時。不帶則為最近一小時 |

資料太多時依時間合併，最多約 500 點。`bucketSeconds` 是每一點合併的秒數，`points` 的每一點有 `time`、`average`、`min`、`max`；沒有資料的時段不會有點。布林值以 0、1 表示，文字點位不能查詢趨勢。

### MQTT 連線

> 舊網址 `/api/brokers/...` 仍可呼叫，與 `/api/mqtt-brokers/...` 是同一組 API（伺服器內部改寫，不轉址），新的呼叫端請使用 `/api/mqtt-brokers`。回應欄位名稱不變。

| 方法 | 路徑 | 說明 |
|---|---|---|
| GET | `/api/mqtt-brokers` | 列出所有 MQTT 連線（含連線狀態、使用中的設備、電流環、CNC 與 PLC 總數 `deviceCount`，不含密碼） |
| GET | `/api/mqtt-brokers/{id}` | 取得單一 MQTT 連線 |
| POST | `/api/mqtt-brokers` | 新增 MQTT 連線，新增後立即在背景連線 |
| PUT | `/api/mqtt-brokers/{id}` | 編輯 MQTT 連線（不帶的欄位維持原值；不帶密碼維持原密碼，傳空字串代表清除） |
| DELETE | `/api/mqtt-brokers/{id}` | 刪除 MQTT 連線（仍有 ITRI 設備、電流環、CNC 或 PLC 使用時回 400） |

欄位：`name`（不可重複）、`host`、`port`（預設 1883）、`username`、`password`、`useTls`、`allowUntrustedCertificate`（TLS 時不驗證伺服器憑證，自簽憑證用，預設 false）、`defaultTopicPrefix`。
設定檔中的預設連線（Id 全為 0）不可透過 API 修改或刪除。

### 範例

```bash
# 新增設備
curl -X POST http://localhost:9200/api/devices \
  -H 'Content-Type: application/json' \
  -d '{"name":"CNC-07","topicPrefix":"factory/line1","intervalSeconds":1}'

# 開始生產 / 暫停 / 結束
curl -X POST http://localhost:9200/api/devices/{id}/start
curl -X POST http://localhost:9200/api/devices/{id}/pause
curl -X POST http://localhost:9200/api/devices/{id}/stop

# 觸發警報 / 解除警報
curl -X POST http://localhost:9200/api/devices/{id}/alarm \
  -H 'Content-Type: application/json' \
  -d '{"code":"2001"}'
curl -X POST http://localhost:9200/api/devices/{id}/clear-alarm

# 新增電流環，再切換為運轉
curl -X POST http://localhost:9200/api/power-analyzers \
  -H 'Content-Type: application/json' \
  -d '{"name":"meter-01","topicPrefix":"factory/line1/finder","intervalSeconds":3,"runningCurrent":10,"standbyCurrent":1.5}'
curl -X POST http://localhost:9200/api/power-analyzers/{id}/run

# 新增 PLC
curl -X POST http://localhost:9200/api/plcs \
  -H 'Content-Type: application/json' \
  -d '{"name":"plc-01","tags":[{"name":"Ready","address":"M0","dataType":"Bool","initialValue":"true"},{"name":"Count","address":"D100","dataType":"Int32","mode":"Increment","max":999999}]}'

# 新增 SINUMERIK，再觸發指定的警報
curl -X POST http://localhost:9200/api/plcs \
  -H 'Content-Type: application/json' \
  -d '{"name":"siemens-01","category":"Sinumerik"}'
curl -X POST http://localhost:9200/api/plcs/{id}/cnc-state \
  -H 'Content-Type: application/json' \
  -d '{"state":"Alarm","alarmCode":"10620"}'

# 新增三菱 MELSEC 與歐姆龍 SYSMAC，使用範例點位
curl -X POST http://localhost:9200/api/plcs \
  -H 'Content-Type: application/json' \
  -d '{"name":"melsec-01","category":"Melsec"}'
curl -X POST http://localhost:9200/api/plcs \
  -H 'Content-Type: application/json' \
  -d '{"name":"omron-01","category":"Sysmac"}'

# 新增 SIMATIC S7，自訂點位
curl -X POST http://localhost:9200/api/plcs \
  -H 'Content-Type: application/json' \
  -d '{"name":"s7-01","category":"S7","tags":[{"name":"Speed","address":"DB1.DBW2","dataType":"Int16","mode":"Random","min":1480,"max":1500}]}'

# 新增 Mazak（不帶 tags 時使用範例點位），再觸發警報
curl -X POST http://localhost:9200/api/plcs \
  -H 'Content-Type: application/json' \
  -d '{"name":"mazak-01","category":"Mazak"}'
curl -X POST http://localhost:9200/api/plcs/{id}/cnc-state \
  -H 'Content-Type: application/json' \
  -d '{"state":"Alarm","alarmCode":"113"}'

# 新增 MQTT 連線
curl -X POST http://localhost:9200/api/mqtt-brokers \
  -H 'Content-Type: application/json' \
  -d '{"name":"Line 2","host":"mqtt.example.com","port":1883,"username":"user","password":"secret","defaultTopicPrefix":"factory/line2"}'

# 把設備改發送到其他連線
curl -X PUT http://localhost:9200/api/devices/{id} \
  -H 'Content-Type: application/json' \
  -d '{"brokerId":"<連線 Id>"}'
```

## MQTT 訊息格式

### ITRI 設備

每台設備每次發送 11 則訊息，Topic 根路徑為 `{Topic 前綴}/{設備名稱}`：

```mermaid
flowchart LR
    Root["{Topic 前綴}/{設備名稱}"] --> IC["IsConnected"]
    Root --> C["controller"]
    C --> M["operatingmode"]
    C --> S["operatingstatus"]
    C --> P["partcount"]
    C --> O["operationtime"]
    C --> CT["cycletime"]
    C --> R["runtime"]
    C --> A["alarmstatus"]
    C --> L["log"] --> AH["alarmhistory"]
    C --> PG["program"]
    C --> CB["currentblock"]
```


| Topic | 型別 | 範例 | 說明 |
|---|---|---|---|
| `…/IsConnected` | bool | `true` | 控制器是否連線，固定為 true；停止發送時最後一次為 false |
| `…/controller/operatingmode` | int | `2` | 加工模式：0 JOG（寸動）、1 MDI（手動）、2 MEM（自動） |
| `…/controller/operatingstatus` | int | `2` | 運行狀態：0 準備就緒（待機）、1 暫停中、2 運行中（生產中） |
| `…/controller/partcount` | int | `128` | 累計完工次數，依生產控制計算 |
| `…/controller/operationtime` | string | `19:06:57` | 累積加工時間，只有生產中才增加，生產結束不歸零 |
| `…/controller/cycletime` | string | `00:01:27` | 單次加工時間（生產中隨機，待機 / 暫停時固定） |
| `…/controller/runtime` | string | `20:30:37` | 累計開機時間，發送開啟期間持續增加 |
| `…/controller/alarmstatus` | bool | `false` | 是否有警報，由使用者觸發與解除，與生產狀態無關 |
| `…/controller/log/alarmhistory` | string | `2026-01-01 10:00:00.000\| 2003\| EX \|  SPINDLE OVERHEAT;2026-01-01 10:05:00.000\| 3001\| PS \| 找不到加工程式` | 警報紀錄，格式同實際設備，見下方說明；解除後仍保留，尚未發生過時為空字串 |
| `…/controller/program` | string | `O1001` | 加工程式名稱，每次從待機開始生產時更換 |
| `…/controller/currentblock` | string | `G01 X100. F500` | 當前執行的 NC code，生產中每秒換一行，暫停時固定，待機時為空字串 |

- alarmhistory 照實際 ITRI 設備的格式：
  - 每筆為「時間\| 警報碼\| 等級 \| 訊息」，欄位前後的空白照實際設備：警報碼前一個空白，等級前後各一個空白，EX 的訊息前兩個空白，其他等級一個空白。
  - 時間為台灣時間，毫秒固定為 `.000`。
  - 等級為 `EX`（外部警報）、`PS`（程式警報）、`OT`（超程警報）。
  - 多筆以 `;` 分隔，最後一筆後面沒有 `;`。**最舊的在最前面**，新警報接在最後面；最多 10 筆（實際設備為 50 筆），滿了之後排除最前面最早的。
- 除了 `IsConnected`，Topic 一律全小寫。這是 ITRI 設備實際的格式，不套用本專案的命名規範；MQTT Topic 會區分大小寫，改成駝峰下游會收不到。
- Payload 是純文字（數字、`true` / `false`、字串），字串不加雙引號，時間欄位為 .NET `TimeSpan` 字串格式（`[d.]hh:mm:ss[.fffffff]`）。
- 編碼為 UTF-8，中文直接輸出，不轉成 `\uXXXX`。
- QoS 0，retain = false。
- 訂閱範例：

```bash
mosquitto_sub -h <host> -p 1883 -u <帳號> -P <密碼> -t 'factory/line1/CNC-07/#' -v
```

### 電流環

每個電流環每次發送一則 JSON，Topic 為 `{Topic 前綴}/{電流環名稱}`，例：`factory/line1/finder/meter-01`。

```json
{"ts":"2026-12-17T04:30:00.1234567+00:00","voltage":221.3,"current":10342,"powerConsumption":2036.9,"powerFactor":0.89,"totalEnergy":1234.567891,"frequence":60.01}
```

| 欄位 | 單位 | 說明 |
|---|---|---|
| `ts` | | 量測時間（UTC，.NET round-trip 格式） |
| `voltage` | V | 電壓 |
| `current` | **mA** | 電流；畫面與 API 設定用的是 A，發送時才換算成 mA。反接時仍為正值 |
| `powerConsumption` | W | 有效功率；反接時為負值 |
| `powerFactor` | | 功率因數；停機時為 0，反接時為負值 |
| `totalEnergy` | kWh | 累計用電量，不歸零；反接時遞減 |
| `frequence` | Hz | 頻率，欄位名稱刻意維持此拼法 |

- 單位（mA、W、kWh）與 Finder 6M.Tx 的 Modbus 規格一致。
- QoS 0，retain = false。

### PLC

每台 PLC 每次發送一則 JSON，包含所有點位，Topic 為 `{Topic 前綴}/{PLC 名稱}`，例：`factory/line1/plc/plc-01`。這是本專案自訂的格式，不是特定廠牌或閘道器的格式；所有類別都使用相同格式。

```json
{"ts":"2026-12-22T04:30:00.1234567+00:00","running":true,"tags":[{"name":"Ready","address":"M0","value":true},{"name":"Count","address":"D100","value":128},{"name":"Temperature","value":25.37}]}
```

| 欄位 | 說明 |
|---|---|
| `ts` | 取值時間（UTC，.NET round-trip 格式） |
| `running` | true 為 RUN，false 為 STOP |
| `tags[].name` | 點位名稱，順序與設定相同 |
| `tags[].address` | 位址，沒有設定時不會有這個欄位 |
| `tags[].value` | 依型別為布林、數字或字串 |

- QoS 0，retain = false。
