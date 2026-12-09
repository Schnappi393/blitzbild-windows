namespace Blitzbild.Ai;

public interface ISecretStore
{
    string? ReadKey(AiProvider provider);
    void WriteKey(AiProvider provider, string apiKey);
    void DeleteKey(AiProvider provider);
}
