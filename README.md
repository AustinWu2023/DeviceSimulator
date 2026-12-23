# DeviceSimulator

模擬正式環境實際設備的服務，目前支援工研院（ITRI）CNC 模組、電流環（Finder 電表）與 PLC：在 Web UI 自行新增模擬設備、手動控制生產狀態，依設定的間隔把資料發送到 MQTT，供下游系統開發與測試使用。

> **僅供開發與測試，請勿連接正式環境的 MQTT Broker**，避免下游系統把模擬資料當成真實設備的資料。

## 功能

- **模擬設備**：自訂設備名稱、Topic 前綴、發送間隔（預設 1 秒），每台設備依 ITRI 格式發送 11 個 Topic。
- **生產控制**：手動開始（每個發送間隔 PartCount +1）、暫停、結束（歸零），operatingstatus 跟著切換；可關閉發送模擬機台關機。
- **警報**：手動觸發與解除警報，可多台一次操作，不影響生產。
- **電流環**：模擬電壓、電流、功率與累計用電量，可切換運轉 / 待機 / 停機，也能模擬反接與電表斷線。
- **PLC**：自訂點位（名稱、位址、型別）與數值變化方式（固定、遞增、隨機、切換），可切換 RUN / STOP，不限廠牌；選擇 Siemens SIMATIC S7、三菱 MELSEC 或歐姆龍 SYSMAC 時會檢查位址格式。
- **CNC**：支援 FANUC、Mazak、Siemens SINUMERIK、三菱 M80 / M800，點位可連動內建的 CNC 加工循環（主軸、進給、座標、件數、狀態訊號），並可切換加工中、進給保持、緊急停止，或挑選警報種類觸發。
- **多 MQTT 連線**：每台設備可選擇發送到哪個 Broker，斷線自動重連。
- **戰情看板**：ITRI 設備、CNC、PLC 與電流環的即時 KPI 與卡片，電流環有最近 5 分鐘的電流曲線，支援篩選、色調切換與全螢幕。
- **生產紀錄**：自動記錄 ITRI 設備與 CNC 每次生產的時間、產量、暫停與警報，刪除設備後仍可查詢。
- **設備數據**（選用）：把每次發送的數值存進 InfluxDB 3，保留 30 天，可查看趨勢圖。
- **AI 助理**（選用，只在本機使用）：用對話查詢設備、產量與數據，查得到的範圍和自己的角色相同；使用本機的 Ollama 模型，資料不會送到外部。
- **登入與權限**：管理員、設備工程師兩種帳號，戰情看板免登入。
- **REST API**：FastEndpoints + Swagger，與 Web UI 即時同步。
- 設備與連線設定存在 PostgreSQL，重啟後還原；第一次啟動會建立範例設備（預設不發送）。
- 可擴充其他種類的設備，做法見 [docs/modules.md](docs/modules.md)。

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

開啟 `http://<host>:9200`，戰情看板不用登入就能看。其他頁面請用[預設帳號](#預設帳號)登入。到 ITRI CNC 頁開啟範例設備的「發送」即可；也可以到 ITRI CNC 頁按「＋ 新增設備」→「開始」。
停止：`make ENV=dev VERSION=0.0.1 down`。本機開發可用 Aspire 啟動網站，資料庫與 Broker 會連到你已有的服務，沒有設定時自動啟動，請見 [docs/development.md](docs/development.md)。

## 預設帳號

第一次啟動時自動建立，首次登入必須修改密碼（至少 8 個字元）：

| 帳號 | 初始密碼 | 角色 | 可以使用 |
|---|---|---|---|
| 不用登入 | – | 訪客 | 戰情看板 |
| `engineer` | `1234` | 設備工程師 | 戰情看板、設備、MQTT 連線、API 文件 |
| `admin` | `1234` | 管理員 | 全部，包含歷史數據與帳號管理 |

部署後請立刻登入並修改兩個帳號的密碼，改完之前連得到網站的人都能登入。忘記密碼時見 [docs/operations.md](docs/operations.md#帳號與登入)。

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
