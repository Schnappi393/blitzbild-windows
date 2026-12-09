namespace Blitzbild.Ai;

public enum AiProvider
{
    Gemini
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
        AiProvider.Gemini => "Gemini",
        _ => provider.ToString()
    };

    public static bool IsLocal(this AiProvider provider) => false;

    public static bool RequiresApiKey(this AiProvider provider) => true;

    public static string DefaultModel(this AiProvider provider) => provider switch
    {
        AiProvider.Gemini => "gemini-2.5-flash",
        _ => "gemini-2.5-flash"
    };

    public static IReadOnlyList<string> StableModels(this AiProvider provider) => provider switch
    {
        AiProvider.Gemini =>
        [
            "gemini-2.5-flash",
            "gemini-2.5-pro",
            "gemini-2.5-flash-lite",
            "gemini-2.0-flash"
        ],
        _ => []
    };
}
