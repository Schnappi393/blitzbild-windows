namespace Blitzbild.Ai;

public enum AiProvider
{
    Gemini,
    Ollama,
    LmStudio
}

public sealed class AiReviewException : Exception
{
    public bool AlreadyLogged { get; }

    public AiReviewException(string message, bool alreadyLogged = false) : base(message)
    {
        AlreadyLogged = alreadyLogged;
    }
}

public static class AiProviderMetadata
{
    public static string DisplayName(this AiProvider provider) => provider switch
    {
        AiProvider.Gemini => "Gemini",
        AiProvider.Ollama => "Ollama",
        AiProvider.LmStudio => "LM Studio",
        _ => provider.ToString()
    };

    public static bool IsLocal(this AiProvider provider) =>
        provider is AiProvider.Ollama or AiProvider.LmStudio;

    public static bool RequiresApiKey(this AiProvider provider) =>
        provider == AiProvider.Gemini;

    public static string DefaultModel(this AiProvider provider) => provider switch
    {
        AiProvider.Gemini => "gemini-3.5-flash-lite",
        AiProvider.Ollama => "gemma4:12b",
        AiProvider.LmStudio => "gemma-4-12b",
        _ => "gemini-3.5-flash-lite"
    };

    public static string DefaultBaseUrl(this AiProvider provider) => provider switch
    {
        AiProvider.Gemini => AiSettings.DefaultGeminiBaseUrl,
        AiProvider.Ollama => AiSettings.DefaultOllamaBaseUrl,
        AiProvider.LmStudio => AiSettings.DefaultLmStudioBaseUrl,
        _ => AiSettings.DefaultGeminiBaseUrl
    };

    public static IReadOnlyList<string> StableModels(this AiProvider provider) => provider switch
    {
        AiProvider.Gemini =>
        [
            "gemini-3.5-flash-lite",
            "gemini-3.8-flash",
            "gemini-3.6-flash",
            "gemini-3.1-pro-preview"
        ],
        AiProvider.Ollama =>
        [
            "gemma4:12b",
            "qwen3-vl:8b",
            "qwen3.5:4b",
            "qwen3.8:27b",
            "minicpm-v4.6"
        ],
        AiProvider.LmStudio =>
        [
            "gemma-4-12b",
            "qwen3-vl-8b",
            "qwen3.5-4b",
            "qwen3.8-27b"
        ],
        _ => []
    };

    public static bool IsRetiredLegacyModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return false;
        }

        var trimmed = model.Trim();
        return trimmed.Equals("gemini-2.5-flash", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("gemini-2.5-pro", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("gemini-2.5-flash-lite", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("gemini-2.0-flash", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("gemini-2.0-flash-lite", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("gemini-1.5-flash", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("gemini-1.5-pro", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("gemini-1.0-", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("gemini-1.5-", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("gemini-2.0-", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("gemini-2.5-", StringComparison.OrdinalIgnoreCase);
    }
}
