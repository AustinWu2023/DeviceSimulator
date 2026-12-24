using Microsoft.AspNetCore.Rewrite;
using System.Text.Json.Serialization;
using DeviceSimulator.Persistence;
using DeviceSimulator.Telemetry;
using EnergyMeterSimulator;
using FastEndpoints;
using FastEndpoints.Swagger;
using ItriCncSimulator;
using Microsoft.AspNetCore.Authentication;
using SimulatorWeb.Accounts;
using SimulatorWeb.Assistant;
using SimulatorWeb.Components;
using SimulatorWeb.Observability;
using MqttBrokerManagement;
using PlcSimulator;

// WebApplication 預設會依序載入 appsettings.json、appsettings.{環境}.json、環境變數（環境變數優先）
var builder = WebApplication.CreateBuilder(args);

// OpenTelemetry 與健康檢查（Aspire 儀表板使用）
builder.AddServiceDefaults();

// 資料庫存檔，MQTT 連線與各模組共用
builder.Services.AddSimulatorPersistence(builder.Configuration);

// 共用的 MQTT 連線管理
builder.Services.AddMqttBrokerManagement(builder.Configuration);

// 設備數據（選用，沒有設定 InfluxDB 時不記錄）。必須在模擬模組之前註冊，關閉時才能寫完最後的資料
builder.Services.AddDeviceTelemetry(builder.Configuration);

// 模擬模組：新增模組時在這裡註冊
builder.Services.AddItriCncSimulator(builder.Configuration);
builder.Services.AddEnergyMeterSimulator(builder.Configuration);
builder.Services.AddPlcSimulator(builder.Configuration);

// Web UI（Blazor Server）
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddScoped<SimulatorWeb.Components.Shared.ToastService>();

// 登入與角色權限
builder.Services.AddAccountAuthentication();

// AI 助理（選用，沒有設定 Ollama 時不啟用）
builder.Services.AddAssistant(builder.Configuration);

// 內容記錄（選用，只供本機開發）。必須在設備數據與資料庫之後註冊
builder.Services.AddContentCapture(builder.Configuration, builder.Environment);

// REST API（FastEndpoints）+ Swagger 文件
builder.Services.AddFastEndpoints()
    .SwaggerDocument(o =>
    {
        o.EnableJWTBearerAuth = false; // 使用 Cookie 登入
        o.AutoTagPathSegmentIndex = 0; // 標籤由各端點自行指定
        o.ShortSchemaNames = true;
        o.DocumentSettings = s =>
        {
            s.Title = "DeviceSimulator API";
            s.Version = "v1";
            s.Description = "ITRI 設備、電流環、CNC 與 PLC 的模擬控制，與 Web UI 共用同一份資料。";
        };
    });

var app = builder.Build();

// 建立或更新資料表、匯入舊的 JSON 存檔、建立預設帳號與範例設備。連不上資料庫時停止啟動。
// 必須是第一步：下面的 UseFastEndpoints 會建立各個 Manager，並載入設備
await app.Services.InitializeDatabaseAsync();

// API 改名：/api/current-loops → /api/power-analyzers、/api/brokers → /api/mqtt-brokers。
// 舊網址在伺服器內部改寫到新網址，不用轉址，避免既有呼叫端的 POST、PUT 被 HTTP 用戶端改成 GET。
// 改寫必須在比對路由之前，所以明確呼叫 UseRouting。
app.UseRewriter(new RewriteOptions()
    .AddRewrite(@"^api/current-loops(/.*)?$", "api/power-analyzers$1", skipRemainingRules: true)
    .AddRewrite(@"^api/brokers(/.*)?$", "api/mqtt-brokers$1", skipRemainingRules: true));
app.UseRouting();

// 沒有設定權限的網址都要登入。Swagger 沒有自己的路由，也由這裡擋下，所以必須在它之前
app.UseAuthentication();
app.UseAuthorization();

// 有開啟時，把 API 收到與回傳的內容寫進追蹤
app.UseContentCapture();

app.UseAntiforgery();
app.MapStaticAssets().AllowAnonymous(); // .NET 9+：靜態檔帶指紋與壓縮

// API：/api/...，Swagger UI：/swagger
app.UseFastEndpoints(c =>
    {
        c.Endpoints.RoutePrefix = "api";
        c.Serializer.Options.Converters.Add(new JsonStringEnumConverter());
        c.Errors.UseProblemDetails();
    })
    .UseSwaggerGen();

// 健康檢查：/health、/alive（只在 Development）
app.MapDefaultEndpoints();

// 戰情看板已改為首頁，保留舊網址給既有書籤使用
app.MapGet("/dashboard", () => Results.Redirect("/")).AllowAnonymous().ExcludeFromDescription();

// 頁面改名，保留舊網址給既有書籤使用
app.MapGet("/current-loops", () => Results.Redirect("/power-analyzers")).ExcludeFromDescription();
app.MapGet("/brokers", () => Results.Redirect("/mqtt-brokers")).ExcludeFromDescription();

// 登出。Cookie 是 SameSite=Lax，不需要防偽權杖
app.MapPost("/logout", async (HttpContext http) =>
{
    await http.SignOutAsync();
    return Results.Redirect("/");
}).AllowAnonymous().ExcludeFromDescription();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AllowFrameworkFiles();

//如需除錯，可取消註解下列兩行，輸出目前的設定內容
// var cfgDump = ((IConfigurationRoot)app.Services.GetRequiredService<IConfiguration>()).GetDebugView();
// app.Logger.LogInformation("CONFIG DUMP:\n{dump}", cfgDump);

//輸出目前所用的MQTT設定
var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Boot");
logger.LogInformation("Environment = {env}", app.Environment.EnvironmentName);
logger.LogInformation("MQTT Host   = {host}", builder.Configuration["MQTT:Host"]);
logger.LogInformation("BasePrefix  = {pfx}", builder.Configuration["MQTT:BaseTopicPrefix"]);

app.Run();
