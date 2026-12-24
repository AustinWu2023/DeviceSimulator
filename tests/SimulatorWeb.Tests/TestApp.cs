using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceSimulator.Telemetry;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MqttBrokerManagement;

// FastEndpoints 的設定是全域的，同時啟動多個網站會互相影響
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SimulatorWeb.Tests;

/// <summary>
/// 在測試程式內啟動真正的網站，使用測試專用的 PostgreSQL，檔案放在暫存資料夾。
/// 設定檔裡是共用的 MQTT Broker，所以移除背景發送（連線也由它啟動），測試不會連到任何 Broker。
/// </summary>
internal sealed class TestApp : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _dataDirectory;

    public TestApp(string connectionString, string dataDirectory, ManualTime time)
    {
        _connectionString = connectionString;
        _dataDirectory = dataDirectory;
        Time = time;
    }

    public ManualTime Time { get; }
    public bool SeedDemoData { get; init; }

    /// <summary>AI 助理使用的假模型，null 代表不啟用</summary>
    public IChatClient? Model { get; init; }

    public ITelemetryQuery? Telemetry { get; init; }

    /// <summary>把內容寫進追蹤</summary>
    public bool CaptureContent { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("MQTT:Host", "127.0.0.1");
        builder.UseSetting("MQTT:Username", "");
        builder.UseSetting("MQTT:Password", "");
        builder.UseSetting("MQTT:BaseTopicPrefix", "test/line1");
        builder.UseSetting("Worker:IntervalMs", "2000");
        builder.UseSetting("CurrentLoop:IntervalMs", "4000");
        builder.UseSetting("Plc:IntervalMs", "5000");
        builder.UseSetting("ConnectionStrings:DeviceSimulator", _connectionString);
        builder.UseSetting("Telemetry:Influx:Url", ""); // 不可寫入開發者自己設定的 InfluxDB
        builder.UseSetting("Assistant:Ollama:Url", Model is null ? "" : "http://127.0.0.1:1"); // 不可使用開發者自己的 Ollama
        builder.UseSetting("Observability:CaptureContent", CaptureContent ? "true" : "false"); // 不可使用開發者自己的設定
        if (CaptureContent)
        {
            builder.UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:1"); // 沒有接收端，結束時不等待
            builder.UseSetting("OTEL_EXPORTER_OTLP_TIMEOUT", "100");
        }
        builder.UseSetting("Database:SeedDemoData", SeedDemoData ? "true" : "false");
        builder.UseSetting("Storage:KeysDirectory", Path.Combine(_dataDirectory, "keys"));
        builder.UseSetting("Storage:BrokersFile", Path.Combine(_dataDirectory, "brokers.json"));
        builder.UseSetting("Storage:DevicesDirectory", Path.Combine(_dataDirectory, "devices"));
        builder.UseSetting("Storage:DevicesFile", Path.Combine(_dataDirectory, "devices.json"));
        builder.UseSetting("Storage:CurrentLoopsFile", Path.Combine(_dataDirectory, "current-loops.json"));
        builder.UseSetting("Storage:PlcsFile", Path.Combine(_dataDirectory, "plcs.json"));

        builder.ConfigureTestServices(services =>
        {
            foreach (var worker in services.Where(IsPublishWorker).ToList()) services.Remove(worker);
            services.AddSingleton<TimeProvider>(Time);
            if (Model is not null) services.AddSingleton(Model);
            if (Telemetry is not null) services.AddSingleton(Telemetry);
            services.Configure<PasswordHasherOptions>(o => o.IterationCount = 1); // 每個測試都要登入，不需要真正的強度
        });
    }

    private static bool IsPublishWorker(ServiceDescriptor s) =>
        s.ServiceType == typeof(IHostedService) && !s.IsKeyedService &&
        s.ImplementationType?.BaseType is { IsGenericType: true } type &&
        type.GetGenericTypeDefinition() == typeof(PublishWorker<>);
}

/// <summary>每個測試使用全新的網站與空白資料庫，<see cref="Http"/> 已用管理員登入</summary>
public abstract class ApiTest : IDisposable
{
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero));
    private readonly string _connectionString = TestDatabase.Create();
    private TestApp _app;

    protected const string InitialPassword = "1234";
    protected const string Password = "test-password";

    protected ApiTest()
    {
        DataDirectory = Directory.CreateTempSubdirectory("simulator-web-tests-").FullName;
        _app = new TestApp(_connectionString, DataDirectory, _time) { Model = Model, Telemetry = Telemetry, CaptureContent = CaptureContent };
        Http = SignInAsync("admin", firstTime: true).GetAwaiter().GetResult();
    }

    protected IServiceProvider Services => _app.Services;
    protected string DataDirectory { get; }
    protected HttpClient Http { get; private set; }

    /// <summary>需要 AI 助理的測試覆寫成假模型。建構時就會讀取，必須用欄位初始值設定</summary>
    protected virtual IChatClient? Model => null;

    /// <summary>需要設備數據的測試覆寫，null 代表沒有設定 InfluxDB</summary>
    protected virtual ITelemetryQuery? Telemetry => null;

    /// <summary>需要把內容寫進追蹤的測試覆寫</summary>
    protected virtual bool CaptureContent => false;

    protected void Advance(double seconds) => _time.Advance(seconds);

    /// <summary>重新啟動網站，保留資料庫</summary>
    protected void Restart()
    {
        _app.Dispose();
        _app = new TestApp(_connectionString, DataDirectory, _time) { Model = Model, Telemetry = Telemetry, CaptureContent = CaptureContent };
        Http = SignInAsync("admin").GetAwaiter().GetResult();
    }

    /// <summary>登入並回傳專用的 HttpClient</summary>
    /// <param name="firstTime">使用初始密碼登入，並改成 <see cref="Password"/></param>
    protected async Task<HttpClient> SignInAsync(string username, bool firstTime = false)
    {
        var http = NewClient();
        using var login = await LoginAsync(http, username, firstTime ? InitialPassword : Password);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        if (!firstTime) return http;
        using var change = await http.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = InitialPassword, newPassword = Password });
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        return http;
    }

    protected static Task<HttpResponseMessage> LoginAsync(HttpClient http, string username, string password) =>
        http.PostAsJsonAsync("/api/auth/login", new { username, password });

    protected async Task<JsonElement> GetJson(string url) => await Http.GetFromJsonAsync<JsonElement>(url);

    /// <summary>送出請求、確認狀態碼，並回傳內容（沒有內容時為 default）</summary>
    protected async Task<JsonElement> Send(HttpMethod method, string url, int expectedStatus, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == expectedStatus,
            $"{method} {url} 預期 {expectedStatus}，實際 {(int)response.StatusCode}：{text}");
        return text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }

    protected Task<JsonElement> Post(string url, int expectedStatus, object? body = null) =>
        Send(HttpMethod.Post, url, expectedStatus, body);

    protected static string? Text(JsonElement json, string property) => json.GetProperty(property).GetString();

    /// <summary>沒有登入的 HttpClient</summary>
    protected HttpClient NewClient() => _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public void Dispose()
    {
        _app.Dispose();
        Directory.Delete(DataDirectory, recursive: true);
        TestDatabase.Drop(_connectionString);
        GC.SuppressFinalize(this);
    }
}
