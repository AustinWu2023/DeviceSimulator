using Microsoft.Extensions.Configuration;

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
    web.WithEnvironment("ConnectionStrings__DeviceSimulator", connectionString);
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
    web.WithEnvironment("MQTT__HOST", mqttHost)
        .WithEnvironment("MQTT__PORT", settings.GetValue("AppHost:MqttPort", 1883).ToString());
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

// 兩種情況都是免帳密的本機 Broker，一併覆寫 shell 或 user secrets 中的帳密
web.WithEnvironment("MQTT__USERNAME", "")
    .WithEnvironment("MQTT__PASSWORD", "")
    .WithEnvironment("MQTT__USETLS", "false");

builder.Build().Run();
