namespace Blitzbild.Ai;

public enum AiProvider
{
    OpenAi,
    Claude,
    LmStudio,
    Ollama
}

public sealed class AiReviewException : Exception
{
    public AiReviewException(string message) : base(message)
    {
    }
}

public static class AiProviderMetadata
{
    public static string DisplayName(this AiProvider provider) => provider switch
    {
        AiProvider.OpenAi => "OpenAI",
        AiProvider.Claude => "Claude",
        AiProvider.LmStudio => "LM Studio",
        AiProvider.Ollama => "Ollama",
        _ => provider.ToString()
    };

    public static bool IsLocal(this AiProvider provider) =>
        provider is AiProvider.LmStudio or AiProvider.Ollama;

    public static bool RequiresApiKey(this AiProvider provider) =>
        provider is AiProvider.OpenAi or AiProvider.Claude;

    public static string DefaultModel(this AiProvider provider) => provider switch
    {
        AiProvider.OpenAi => "gpt-5.4",
        AiProvider.Claude => "claude-sonnet-4-6",
        AiProvider.LmStudio => "qwen/qwen3-vl-4b",
        AiProvider.Ollama => "qwen2.5vl:7b",
        _ => string.Empty
    };

    public static IReadOnlyList<string> StableModels(this AiProvider provider) => provider switch
    {
        AiProvider.OpenAi => ["gpt-6.1-terra", "gpt-6.2-astra", "gpt-6.2-sol", "gpt-5.4", "gpt-5.4-mini"],
        AiProvider.Claude => ["claude-opus-5-5", "claude-sonnet-5-5", "claude-sonnet-4-6"],
        _ => []
    };
}
