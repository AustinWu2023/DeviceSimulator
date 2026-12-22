// 本機開發用：一次啟動 MQTT Broker 與 SimulatorWeb，並提供 Aspire 儀表板。部署仍使用 Docker Compose。
var builder = DistributedApplication.CreateBuilder(args);

// 本機專用的 Broker（允許匿名連線）。對外用 1884，避免和自行啟動的 mosquitto（1883）衝突
var mqtt = builder.AddContainer("mqtt", "eclipse-mosquitto", "2")
    .WithBindMount("mosquitto.conf", "/mosquitto/config/mosquitto.conf", isReadOnly: true)
    .WithEndpoint(port: 1884, targetPort: 1883, scheme: "tcp", name: "mqtt");
var mqttEndpoint = mqtt.GetEndpoint("mqtt");

// 覆寫所有連線設定，避免 shell 或 user secrets 的設定讓預設連線指向共用的 Broker
builder.AddDotnetProject("simulator-web", "../SimulatorWeb/SimulatorWeb.csproj")
    .WithHttpEndpoint(port: 9201)
    .WithHttpHealthCheck("/health")
    .WithEnvironment("MQTT__HOST", mqttEndpoint.Property(EndpointProperty.Host))
    .WithEnvironment("MQTT__PORT", mqttEndpoint.Property(EndpointProperty.Port))
    .WithEnvironment("MQTT__USERNAME", "")
    .WithEnvironment("MQTT__PASSWORD", "")
    .WithEnvironment("MQTT__USETLS", "false")
    .WaitFor(mqtt);

builder.Build().Run();
