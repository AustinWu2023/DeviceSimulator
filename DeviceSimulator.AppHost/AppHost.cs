using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

// 本機開發用：啟動 SimulatorWeb 並提供 Aspire 儀表板。部署仍使用 Docker Compose。
// PostgreSQL 與 MQTT Broker 各自判斷：有設定就連到已有的服務，沒設定才啟動專用的容器。
var builder = DistributedApplication.CreateBuilder(args);

var web = builder.AddDotnetProject("simulator-web", "../SimulatorWeb/SimulatorWeb.csproj")
    .WithHttpEndpoint(port: 9201)
    .WithHttpHealthCheck("/health");

// 與 SimulatorWeb 共用同一份 user secrets，直接執行網站時設定過就不用再設定。
// 不使用 builder.Configuration：Aspire 會把 user secrets 複製到 ~/.aspire/secrets 並優先使用，之後修改或移除都不會生效
var settings = new ConfigurationBuilder().AddUserSecrets<Program>().AddEnvironmentVariables().Build();

var connectionString = settings.GetConnectionString("DeviceSimulator");
if (!string.IsNullOrWhiteSpace(connectionString))
{
    // 只在儀表板顯示狀態，不會啟動或停止它。連不上時網站會等到恢復才啟動
    var server = new NpgsqlConnectionStringBuilder(connectionString);
    builder.Services.AddHealthChecks()
        .AddNpgSql(connectionString, name: "postgres-connection", timeout: TimeSpan.FromSeconds(5));
    var database = builder.AddExternalService("postgres", $"tcp://{server.Host}:{server.Port}/")
        .WithHealthCheck("postgres-connection");
    web.WithEnvironment("ConnectionStrings__DeviceSimulator", connectionString).WaitFor(database);
}
else
{
    // 資料存在 volume，密碼自動產生，由 Aspire 保存
    var database = builder.AddPostgres("postgres")
        .WithImage("postgres", "17-alpine")
        .WithDataVolume("device-simulator-aspire-postgres")
        .AddDatabase("DeviceSimulator", "device_simulator");
    web.WithReference(database).WaitFor(database);
}

// 不讀取 MQTT__HOST：那可能是 shell 中指向公司 Broker 的設定，不應該在本機開發時誤用
var mqttHost = settings["AppHost:MqttHost"];
if (!string.IsNullOrWhiteSpace(mqttHost))
{
    var mqttPort = settings.GetValue("AppHost:MqttPort", 1883);
    builder.Services.AddHealthChecks().AddAsyncCheck("mqtt-connection", async cancellationToken =>
    {
        using var client = new TcpClient();
        await client.ConnectAsync(mqttHost, mqttPort, cancellationToken);
        return HealthCheckResult.Healthy();
    }, timeout: TimeSpan.FromSeconds(5));
    // 不用等待：Broker 斷線時網站仍可使用，恢復後會自動重新連線
    builder.AddExternalService("mqtt", $"tcp://{mqttHost}:{mqttPort}/").WithHealthCheck("mqtt-connection");
    web.WithEnvironment("MQTT__HOST", mqttHost).WithEnvironment("MQTT__PORT", mqttPort.ToString());
}
else
{
    // 允許匿名連線。對外用 1884，避免和自行啟動的 mosquitto（1883）衝突
    var mqtt = builder.AddContainer("mqtt", "eclipse-mosquitto", "2")
        .WithBindMount("mosquitto.conf", "/mosquitto/config/mosquitto.conf", isReadOnly: true)
        .WithEndpoint(port: 1884, targetPort: 1883, scheme: "tcp", name: "mqtt");
    var endpoint = mqtt.GetEndpoint("mqtt");
    web.WithEnvironment("MQTT__HOST", endpoint.Property(EndpointProperty.Host))
        .WithEnvironment("MQTT__PORT", endpoint.Property(EndpointProperty.Port))
        .WaitFor(mqtt);
}

// 設備數據是選用功能：有設定才列出，沒設定時網站不記錄，也不會自動啟動容器
var influxUrl = settings["Telemetry:Influx:Url"];
if (!string.IsNullOrWhiteSpace(influxUrl))
{
    var influxToken = settings["Telemetry:Influx:Token"];
    builder.Services.AddHealthChecks().AddAsyncCheck("influxdb-connection", async cancellationToken =>
    {
        // 查詢資料庫清單，連線與 token 都正確才算正常
        using var http = new HttpClient();
        if (!string.IsNullOrEmpty(influxToken)) http.DefaultRequestHeaders.Authorization = new("Bearer", influxToken);
        using var response = await http.GetAsync($"{influxUrl.TrimEnd('/')}/api/v3/configure/database?format=json", cancellationToken);
        return response.IsSuccessStatusCode
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy($"InfluxDB 回應 {(int)response.StatusCode}");
    }, timeout: TimeSpan.FromSeconds(5));
    // 不用等待：InfluxDB 停止時模擬與發送不受影響
    builder.AddExternalService("influxdb", influxUrl.TrimEnd('/') + "/").WithHealthCheck("influxdb-connection");
    web.WithEnvironment("Telemetry__Influx__Url", influxUrl).WithEnvironment("Telemetry__Influx__Token", influxToken ?? "");
}

// AI 助理是選用功能：有設定才列出，只顯示狀態，不會啟動或停止 Ollama
var ollamaUrl = settings["Assistant:Ollama:Url"];
if (!string.IsNullOrWhiteSpace(ollamaUrl))
{
    builder.Services.AddHealthChecks().AddAsyncCheck("ollama-connection", async cancellationToken =>
    {
        using var http = new HttpClient();
        using var response = await http.GetAsync($"{ollamaUrl.TrimEnd('/')}/api/version", cancellationToken);
        return response.IsSuccessStatusCode
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy($"Ollama 回應 {(int)response.StatusCode}");
    }, timeout: TimeSpan.FromSeconds(5));
    // 不用等待：Ollama 停止時只有 AI 助理不能使用
    builder.AddExternalService("ollama", ollamaUrl.TrimEnd('/') + "/").WithHealthCheck("ollama-connection");
    web.WithEnvironment("Assistant__Ollama__Url", ollamaUrl);
}

// 兩種情況都是免帳密的本機 Broker，一併覆寫 shell 或 user secrets 中的帳密
web.WithEnvironment("MQTT__USERNAME", "")
    .WithEnvironment("MQTT__PASSWORD", "")
    .WithEnvironment("MQTT__USETLS", "false");

builder.Build().Run();
