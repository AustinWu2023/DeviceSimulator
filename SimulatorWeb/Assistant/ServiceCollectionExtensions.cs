using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OllamaSharp;

namespace SimulatorWeb.Assistant;

public static class ServiceCollectionExtensions
{
    /// <summary>註冊 AI 助理。沒有設定 Ollama 時不啟用，選單也不會顯示</summary>
    public static IServiceCollection AddAssistant(this IServiceCollection services, IConfiguration config)
    {
        var section = config.GetSection(AssistantOptions.Section);
        services.Configure<AssistantOptions>(section);
        services.AddSingleton<StatusQueries>();
        services.AddSingleton<HistoryQueries>();
        services.AddSingleton<AssistantTools>();
        services.AddScoped<AssistantSession>();

        var options = section.Get<AssistantOptions>() ?? new();
        if (!options.Enabled) return services;
        if (!Uri.TryCreate(options.Ollama.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"{AssistantOptions.Section}:Ollama:Url 不正確，格式例：http://localhost:11434");

        // 逾時由 AssistantService 控制。不使用 IHttpClientFactory：預設的重試與逾時不適合逐字回應
        services.AddSingleton<IChatClient>(sp => new OllamaApiClient(
            new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) })
            {
                BaseAddress = url,
                Timeout = Timeout.InfiniteTimeSpan
            },
            sp.GetRequiredService<IOptions<AssistantOptions>>().Value.Ollama.Model));
        services.AddSingleton<AssistantService>();
        return services;
    }
}
