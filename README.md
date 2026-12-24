# DeviceSimulator

模擬正式環境實際設備的服務，目前支援工研院（ITRI）CNC 模組、電流環（Finder 電表）與 PLC：在 Web UI 自行新增模擬設備、手動控制生產狀態，依設定的間隔把資料發送到 MQTT，供下游系統開發與測試使用。

> **僅供開發與測試，請勿連接正式環境的 MQTT Broker**，避免下游系統把模擬資料當成真實設備的資料。

## 功能

### 可以模擬的設備

| 種類 | 模擬內容 | 可以操作 |
|---|---|---|
| **ITRI CNC** | 依 ITRI 格式發送 11 個 Topic | 開始、暫停、結束生產；觸發與解除警報，可多台一次操作 |
| **CNC**（FANUC、Mazak、SINUMERIK、三菱 M80 / M800） | 內建加工循環，連動主軸、進給、座標、件數與狀態訊號 | 加工中、進給保持、緊急停止；挑選警報種類觸發 |
| **PLC**（不限廠牌） | 自訂點位，數值可固定、遞增、隨機或切換 | RUN / STOP；S7、MELSEC、SYSMAC 會檢查位址格式 |
| **電流環**（Finder 電表） | 電壓、電流、功率與累計用電量 | 運轉、待機、停機；模擬反接與電表斷線 |

每台設備都能設定名稱、Topic 前綴、發送間隔（預設 1 秒）與要發送到哪個 MQTT Broker，斷線會自動重連。

### AI 助理（選用）

用對話查詢設備狀態、警報、產量與數據，例如「目前有哪些設備有警報？」「它昨天生產了幾件？」

- **資料不外流**：使用本機的 Ollama 模型，不會送到外部服務。
- **權限由程式檢查**：每次查詢前確認帳號與角色，不依賴提示詞，模型被騙也拿不到沒有權限的資料。
- **可以核對**：查詢到的資料會附上來源。只能查詢，不能控制設備。

![AI 助理操作動畫](docs/images/chat.gif)

設計與安全說明見 [docs/ai-assistant-design.md](docs/ai-assistant-design.md)。

### 監控與查詢

- **戰情看板**：所有設備的即時 KPI 與卡片，免登入，支援篩選與全螢幕。
- **生產紀錄**：自動記錄 ITRI CNC 與 CNC 每次生產的時間、產量、暫停與警報。
- **設備數據**（選用）：發送的數值存進 InfluxDB 3，保留 30 天，可查看趨勢圖。

### 系統

- **登入與權限**：管理員與設備工程師兩種角色，AI 助理也遵守相同權限。
- **REST API**：提供 Swagger 文件，與 Web UI 即時同步。
- **資料保存**：設定存在 PostgreSQL，重啟後自動還原；第一次啟動會建立範例設備（預設不發送）。
- **可擴充**：能加入其他種類的設備，做法見 [docs/modules.md](docs/modules.md)。

## 部署（Windows / macOS / Linux）

只需要 Git 與 Docker，完整步驟在 **[docs/deploy.md](docs/deploy.md)**，AI 與人工都適用。

**有 AI 工具**（能執行終端機指令，例如 Claude Code）：在要部署的機器上貼上這段：

```text
請幫我把 DeviceSimulator 部署到這台機器的 dev 環境。
如果目前資料夾不是這個專案，請先問我專案放在哪裡。
接著完整閱讀 docs/deploy.md，遵守「給 AI 的規則」，依步驟執行並逐步驗證，最後用文件中的格式回報結果。
```

**沒有 AI 工具**：打開 [docs/deploy.md](docs/deploy.md)，從步驟 0 依序執行，每一步都有預期結果與故障處理。

## 使用 make 快速開始（macOS / Linux）

```bash
# 在專案根目錄（與 Makefile 同一層）
make ENV=dev VERSION=0.0.1 build
make ENV=dev VERSION=0.0.1 up
```

開啟 `http://<host>:9200`，戰情看板不用登入就能看。其他頁面請用[預設帳號](docs/authentication-design.md#預設帳號)登入。到 ITRI CNC 頁開啟範例設備的「發送」即可；也可以到 ITRI CNC 頁按「＋ 新增設備」→「開始」。
停止：`make ENV=dev VERSION=0.0.1 down`。本機開發可用 Aspire 啟動網站，資料庫與 Broker 會連到你已有的服務，沒有設定時自動啟動，請見 [docs/development.md](docs/development.md)。

## 文件

| 想了解 | 文件 |
|---|---|
| 畫面與操作展示（GIF） | [docs/demo.md](docs/demo.md) |
| 系統架構、模擬流程與限制 | [docs/architecture.md](docs/architecture.md) |
| **新增、修改或移除模擬模組（要改哪裡）** | [docs/modules.md](docs/modules.md) |
| 資料庫設計（ER Model、初始資料） | [docs/database-design.md](docs/database-design.md) |
| 生產紀錄與設備數據的設計 | [docs/production-history-design.md](docs/production-history-design.md) |
| 登入、角色權限與預設帳號 | [docs/authentication-design.md](docs/authentication-design.md) |
| AI 助理的設計與安全 | [docs/ai-assistant-design.md](docs/ai-assistant-design.md) |
| REST API 與 MQTT 訊息格式 | [docs/api.md](docs/api.md) |
| 逐步部署指南（AI 與人工共用，跨作業系統） | [docs/deploy.md](docs/deploy.md) |
| 部署、設定、操作與故障處理 | [docs/operations.md](docs/operations.md) |
| 本機開發、單元測試與專案結構 | [docs/development.md](docs/development.md) |
| API 線上文件（Swagger） | `http://<host>:<port>/swagger` |

## 授權與聲明

**著作權所有，保留一切權利。** 本專案公開僅供作品展示與閱讀，沒有提供開源授權；未經作者書面同意，請勿使用、複製、修改或散布。使用的第三方套件依其各自的授權條款。

FANUC、Mazak、Siemens、三菱、歐姆龍、Finder 等名稱與商標屬各公司所有，在此只用來說明模擬的對象。本專案是個人作品，與上述廠商及工研院無關，也未獲其背書。警報碼與訊息整理自公開的手冊與網路資料，僅供模擬，可能與實機不同，請以原廠文件為準；來源見 [docs/architecture.md](docs/architecture.md)。
