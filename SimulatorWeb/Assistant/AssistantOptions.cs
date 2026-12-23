namespace SimulatorWeb.Assistant;

/// <summary>AI 助理的設定。沒有設定 Ollama 的位址時不啟用</summary>
public sealed class AssistantOptions
{
    public const string Section = "Assistant";

    public OllamaOptions Ollama { get; set; } = new();
    public bool Enabled => !string.IsNullOrWhiteSpace(Ollama.Url);

    public sealed class OllamaOptions
    {
        public string Url { get; set; } = "";

        /// <summary>必須支援 function calling</summary>
        public string Model { get; set; } = "qwen3.6:35b-a3b";
    }
}
