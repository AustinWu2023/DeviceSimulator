# ========= build stage =========
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
WORKDIR /src

# 1) 先拷貝專案檔以善用還原快取（視你的檔案實際情況調整）
COPY ./SimulatorWeb/SimulatorWeb.csproj ./SimulatorWeb/
COPY ./ItriCncSimulator/ItriCncSimulator.csproj ./ItriCncSimulator/
COPY ./EnergyMeterSimulator/EnergyMeterSimulator.csproj ./EnergyMeterSimulator/
COPY ./PlcSimulator/PlcSimulator.csproj ./PlcSimulator/
COPY ./MqttBrokerManagement/MqttBrokerManagement.csproj ./MqttBrokerManagement/
COPY ./DeviceSimulator.Persistence/DeviceSimulator.Persistence.csproj ./DeviceSimulator.Persistence/
COPY ./DeviceSimulator.Telemetry/DeviceSimulator.Telemetry.csproj ./DeviceSimulator.Telemetry/
COPY ./DeviceSimulator.ServiceDefaults/DeviceSimulator.ServiceDefaults.csproj ./DeviceSimulator.ServiceDefaults/
# 如果有 NuGet.Config 或 Directory.Packages.props 也建議一起 COPY
# COPY ./NuGet.Config ./
# COPY ./Directory.Packages.props ./

RUN dotnet restore ./SimulatorWeb/SimulatorWeb.csproj

# 2) 再拷貝完整來源碼
COPY . .

# 3) 發佈（如未大量用反射，可考慮開啟精簡；先保持安全）
RUN dotnet publish ./SimulatorWeb/SimulatorWeb.csproj \
    -c Release \
    -o /app/publish \
    /p:UseAppHost=false

# ========= runtime stage =========
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS final

# 允許在 build 或 run 時控制 .NET 環境
# 無Production，預設給Production，透過compose去設定環境參數
ARG DOTNET_ENV=Production 
ENV ASPNETCORE_ENVIRONMENT=${DOTNET_ENV} \
    DOTNET_ENVIRONMENT=${DOTNET_ENV} \
    ASPNETCORE_HTTP_PORTS=8080

# 全球化與時區設定
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    TZ=Asia/Taipei \
    DEBIAN_FRONTEND=noninteractive

# 安裝必要套件（tzdata / ca-certificates / libicu74，Ubuntu 24.04）
RUN apt-get update && apt-get install -y --no-install-recommends \
      tzdata ca-certificates libicu74 \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app

# 非 root 執行；/app/data 存放加密 MQTT 密碼的金鑰與舊的 JSON 存檔（需掛載 volume 才能在重建容器後保留）
RUN useradd -m -u 10001 appuser \
    && mkdir -p /app/data && chown appuser:appuser /app/data

# 拷貝發佈輸出
COPY --from=build /app/publish ./

USER appuser

# Web UI
EXPOSE 8080

# 入口點（Web UI + 背景發送）
ENTRYPOINT ["dotnet", "SimulatorWeb.dll"]