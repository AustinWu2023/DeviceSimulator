# 部署指南（AI 與人工共用）

這份文件可以交給 AI 工具自動執行，也可以自己照著步驟操作，適用 Windows、macOS、Linux。

- **用 AI 部署**：把下方的提示詞貼給能執行終端機指令的 AI 工具（例如 Claude Code）。
- **自己部署**：跳過「給 AI 的規則」，從[步驟 0](#步驟-0確認部署資訊) 依序執行。每個步驟都有「預期結果」，符合才往下做。

## 給 AI 的提示詞

在要部署的機器上開啟 AI 工具，貼上這段：

```text
請幫我把 DeviceSimulator 部署到這台機器的 dev 環境。
如果目前資料夾不是這個專案，請先問我專案放在哪裡。
接著完整閱讀 docs/deploy.md，遵守「給 AI 的規則」，依步驟執行並逐步驗證，最後用文件中的格式回報結果。
```

## 給 AI 的規則

1. 依步驟順序執行，每一步都要確認「預期結果」；不符合時先查[故障處理](#故障處理)，不要跳過。
2. 先判斷作業系統與 shell，再執行指令。
3. 下列動作必須先取得使用者同意：安裝軟體、使用 `sudo` 或系統管理員權限、停止或刪除不屬於本服務的容器或程式、修改專案內的檔案。
4. 禁止刪除資料：不可執行 `docker compose down -v`、`docker volume rm`、`docker volume prune`、`docker system prune`。
5. 不可在對話或回報中顯示 `SimulatorWeb/envs/*.env` 與舊的 `brokers.json`（含改名後的 `brokers.json.migrated-…`）的帳號密碼，也不要執行會印出它們的指令（例如 `docker compose config`，或沒有用 `--format` 限定欄位的 `docker inspect`）。
6. 不可自行新增設備、電流環、CNC 或 PLC，不可開啟範例設備的「發送」，也不可開始生產或切換用電狀態、RUN / STOP，這會把模擬資料送到共用的 MQTT Broker。
7. 不可 commit 或 push。
8. 需要登入或輸入密碼時，請使用者自己操作。
9. 無法解決時停下來，回報失敗的步驟、完整錯誤訊息與已嘗試的方法，不要回報成功。

## 步驟 0：確認部署資訊

目前只有 **dev** 環境。

| 項目 | 值 |
|---|---|
| 網址 | `http://localhost:9200` |
| 容器名稱 | `mockcnc-dev`（網站）、`mockcnc-dev-postgres-1`（資料庫） |
| compose 專案名稱 | `mockcnc-dev` |
| 設定檔 | `SimulatorWeb/envs/dev.env` |

> **為什麼名稱還是 `mockcnc`**：專案原名 MockCncServer，改名為 DeviceSimulator 後，Docker 的映像、容器、compose 專案與 volume 刻意沿用舊名稱。改掉 compose 專案或 volume 名稱會建立新的空 volume，已部署環境的設備、電流環、CNC、PLC 與 MQTT 連線設定會像是消失了，**請勿自行更改**。

> **Windows**：請使用 PowerShell。如果用的是 Git Bash，先執行 `export MSYS_NO_PATHCONV=1`，否則 `/app/data` 這類路徑會被改掉。

## 步驟 1：確認必要工具

不需要安裝 .NET 或 make，只需要 Git 與 Docker。

```text
git --version
docker version
docker compose version
```

**預期結果**：三個指令都成功；`docker version` 同時顯示 Client 與 Server；compose 為 v2 以上。

| 狀況 | 處理 |
|---|---|
| 沒有 Git | 從 <https://git-scm.com/downloads> 安裝 |
| 沒有 Docker（Windows、macOS） | 安裝 [Docker Desktop](https://docs.docker.com/get-started/get-docker/)，macOS 也可用 OrbStack；Windows 需使用 Linux containers 模式（預設） |
| 沒有 Docker（Linux） | 依[官方說明](https://docs.docker.com/engine/install/)安裝 Docker Engine 與 compose plugin |
| 只有 Client，沒有 Server | Docker 沒有啟動：開啟 Docker Desktop / OrbStack，Linux 執行 `sudo systemctl start docker` |
| Linux 出現 `permission denied` | 指令前加 `sudo` |

## 步驟 2：取得原始碼

把整個專案資料夾複製到要部署的機器，再進入專案根目錄：

```text
cd DeviceSimulator
```

**預期結果**：目前資料夾內有 `Dockerfile`、`docker-compose.yml`、`docker-compose.dev.yml`。之後的指令都在這個資料夾執行。

## 步驟 3：檢查是否已有舊版本

```text
docker ps -a --filter name=mockcnc-dev
```

**沒有列出容器**：這是第一次部署，直接到步驟 4。

**有列出容器**：這是更新版本，先備份資料與目前的映像：

```text
docker cp mockcnc-dev:/app/data ../mockcnc-dev-backup
docker commit mockcnc-dev mockcncserver:previous
```

列出的容器包含 `mockcnc-dev-postgres-1` 時，再備份資料庫：

```text
docker exec mockcnc-dev-postgres-1 pg_dump -U device_simulator -Fc -f /tmp/db.dump device_simulator
docker cp mockcnc-dev-postgres-1:/tmp/db.dump ../mockcnc-dev-backup/db.dump
```

沒有列出時，代表舊版本使用 JSON 存檔，更新後第一次啟動會自動匯入資料庫，原始檔案改名保留。

**預期結果**：專案的上一層出現 `mockcnc-dev-backup` 資料夾。若該資料夾已存在，請換一個名稱，避免新舊備份混在一起。

> 備份含有 MQTT 密碼（JSON 存檔是明文；資料庫已加密，但備份內的 `keys` 可以解密），請勿外傳。`mockcncserver:previous` 只留在本機，不要推送到 Registry。

## 步驟 4：建立映像

```text
docker build -t mockcncserver:dev .
```

第一次需要下載基底映像，會花幾分鐘。

**預期結果**：指令成功結束，且 `docker image ls mockcncserver` 列出 `dev` 標籤。

## 步驟 5：啟動服務

```text
docker compose -p mockcnc-dev -f docker-compose.yml -f docker-compose.dev.yml up -d
```

**預期結果**：資料庫顯示 `Healthy`，網站顯示 `Container mockcnc-dev  Started`。第一次會下載 PostgreSQL 與 Mosquitto 映像。更新版本時會自動換掉舊容器，設備資料會保留。

## 步驟 6：驗證

等待約 10 秒後依序確認：

**1. 容器正在執行**，STATUS 為 `Up`，而不是 `Restarting`：

```text
docker ps --filter name=mockcnc-dev
```

**2. 服務有回應**（用瀏覽器開 <http://localhost:9200/health> 也可以）：

```text
curl http://localhost:9200/health
```

Windows PowerShell 請改用 `curl.exe`。預期回傳 `Healthy`。

**3. 資料庫與 MQTT 已就緒**，應看到「已連線並更新資料表」；從 JSON 存檔更新時還有「已從 JSON 存檔匯入 … 筆」，且沒有「[Import] 略過」：

```text
docker logs mockcnc-dev
```

同一份日誌中：

- 應看到「[MQTT:…] 已連線」。只有「無法連線」時，代表網站正常但連不到 MQTT Broker，原因在括號內，見[故障處理](#故障處理)。
- 第一次更新到有登入功能的版本時，應看到「[Auth] 已建立預設帳號：admin、engineer」。

**4. 金鑰資料夾可以寫入**，擁有者必須是 `appuser`：

```text
docker exec mockcnc-dev ls -ld /app/data /app/data/keys
```

**5. 網頁可以開啟**：用瀏覽器開 <http://localhost:9200>，看到「戰情看板」。第一次部署會有 6 台名稱以 `Demo` / `demo` 開頭的範例設備，預設不發送。戰情看板不用登入。

**6. 修改初始密碼**（第一次部署，或第一次更新到有登入功能的版本）：**請使用者立刻執行**。按右上角「登入」，分別用 `admin`、`engineer` 登入，初始密碼都是 `1234`，並依畫面修改。改完之前，連得到網站的人都能搶先登入。之後重新啟動容器時，日誌不再出現「仍在使用初始密碼」就代表都改好了。

**7. 設備資料都在**（更新版本時）：登入後到 ITRI CNC、CNC、PLC 與電流環頁確認原本的設備、電流環、CNC 與 PLC 都還在。

其他電腦請用 `http://<這台機器的 IP>:9200` 開啟；連不上時檢查防火牆是否允許該 port。網站使用 HTTP，密碼在網路上是明文，請只在內部網路使用。

## 步驟 7：回報結果

AI 請用以下格式回報，自己部署可略過：

```text
部署結果：成功 / 失敗（失敗的步驟）
環境：dev
版本：（git log -1 --oneline 的內容）
網址：http://localhost:9200
容器狀態：
MQTT 連線：已連線 / 未連線（原因）
資料庫：已就緒 / 失敗（原因）；匯入筆數（從 JSON 更新時）
初始密碼：已修改 / 待使用者修改
金鑰資料夾擁有者：
備份位置：（第一次部署填「無」）
需要使用者處理的事項：
```

部署完成後，登入並到 ITRI CNC 頁按「＋ 新增設備」，或開啟範例設備的「發送」即可使用，操作說明見 [operations.md](operations.md#日常操作)。多人共用同一個 Broker 時，請使用不同的設備名稱或 Topic 前綴，避免資料混在一起。

## 修改 MQTT 設定

預設連線到 `envs/dev.env` 指定的 Broker，也就是一併啟動的 `mosquitto` 容器，只有同一個 compose 的容器連得到。要連到其他 Broker，建議在網頁的「MQTT 連線」頁新增，不用修改檔案。

必須更換預設連線時，修改 `SimulatorWeb/envs/dev.env` 後重新執行步驟 5。Broker 在這台機器上時，Docker Desktop 的主機名稱是 `host.docker.internal`，不可填 `localhost`。該檔案在版本控制中，請勿把個人設定或密碼 commit 上去。

## 停止與還原

**停止服務**（設備資料保留，重新執行步驟 5 即可恢復）：

```text
docker compose -p mockcnc-dev -f docker-compose.yml -f docker-compose.dev.yml down
```

> 不要加 `-v`，那會刪除所有設備資料。

**退回更新前的版本**（需要步驟 3 的備份；更新後的資料變更會遺失）。

**備份內有 `db.dump`** 時，先還原資料庫：

```text
docker stop mockcnc-dev
docker cp ../mockcnc-dev-backup/db.dump mockcnc-dev-postgres-1:/tmp/db.dump
docker exec mockcnc-dev-postgres-1 dropdb -U device_simulator --force device_simulator
docker exec mockcnc-dev-postgres-1 createdb -U device_simulator device_simulator
docker exec mockcnc-dev-postgres-1 pg_restore -U device_simulator -d device_simulator /tmp/db.dump
```

接著還原網站與 `/app/data`（沒有 `db.dump` 時從這裡開始），依序執行：

```text
docker tag mockcncserver:previous mockcncserver:dev
docker compose -p mockcnc-dev -f docker-compose.yml -f docker-compose.dev.yml up -d
docker stop mockcnc-dev
docker run --rm -u 0 --volumes-from mockcnc-dev --entrypoint find mockcncserver:dev /app/data -mindepth 1 -delete
docker cp ../mockcnc-dev-backup/. mockcnc-dev:/app/data
docker run --rm -u 0 --volumes-from mockcnc-dev --entrypoint chown mockcncserver:dev -R appuser:appuser /app/data
docker start mockcnc-dev
```

`dropdb` 與 `find … -delete` 會清空目前的資料，執行前務必確認備份資料夾存在且有內容；AI 必須先取得使用者同意。完成後重新執行步驟 6。

> 從資料庫版本退回 JSON 版本後，期間的變更只在 JSON。之後再次更新不會重新匯入，因為資料庫已記錄匯入過；要重新匯入，請先備份並清空資料庫（執行上面的 `dropdb` 與 `createdb`）。

## 故障處理

先查看日誌：

```text
docker logs --tail 100 mockcnc-dev
```

| 現象 | 處理 |
|---|---|
| `port is already allocated` 或 `address already in use` | 9200 被占用。用 `docker ps` 找出占用的容器，確認能否停止；不能停止時，把 `docker-compose.dev.yml` 的 `"9200:8080"` 左邊改成其他 port（不要 commit），再執行步驟 5，之後的網址也跟著改 |
| `container name "/mockcnc-dev" is already in use` | 有用其他方式建立的同名容器。先依步驟 3 備份，再用 `docker inspect mockcnc-dev --format "{{json .Mounts}}"` 確認資料存在哪個 volume，與使用者確認後再處理 |
| 建立映像時無法下載 `mcr.microsoft.com` 或 NuGet 套件 | 檢查網路、Proxy 與 VPN，再重試步驟 4 |
| 容器一直 `Restarting` | 查看日誌中的第一個錯誤。出現「無法使用資料庫」時，用 `docker logs mockcnc-dev-postgres-1` 查看資料庫的錯誤 |
| 日誌只有 MQTT「無法連線」 | 確認這台機器能連到 Broker，Broker 是否啟動、帳號密碼是否正確；恢復後會自動重連，不用重啟 |
| 忘記 `admin` 的密碼 | 見 [operations.md](operations.md#帳號與登入) |
| `/app/data` 擁有者是 `root`，或日誌出現 `Permission denied` | 執行下方的權限修正指令 |

**權限修正**（不會刪除資料）：

```text
docker run --rm -u 0 --volumes-from mockcnc-dev --entrypoint chown mockcncserver:dev -R appuser:appuser /app/data
docker restart mockcnc-dev
```

其他操作問題見 [operations.md](operations.md#故障處理)。
