using System.Text.Json;

namespace Blitzbild.Ai;

public sealed class AiSettings
{
    public const string DefaultLmStudioUrl = "http://127.0.0.1:1234";
    public const string DefaultOllamaUrl = "http://127.0.0.1:11434";

    public Dictionary<string, string> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string LmStudioBaseUrl { get; set; } = DefaultLmStudioUrl;
    public string OllamaBaseUrl { get; set; } = DefaultOllamaUrl;

    public string GetModel(AiProvider provider)
    {
        if (Models.TryGetValue(provider.DisplayName(), out var custom) &&
            !string.IsNullOrWhiteSpace(custom))
        {
            return custom.Trim();
        }

        return provider.DefaultModel();
    }

    public void SetModel(AiProvider provider, string? model)
    {
        var trimmed = model?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            Models.Remove(provider.DisplayName());
        }
        else
        {
            Models[provider.DisplayName()] = trimmed;
        }
    }

    public string GetBaseUrl(AiProvider provider) => provider switch
    {
        AiProvider.OpenAi => "https://api.openai.com",
        AiProvider.Claude => "https://api.anthropic.com",
        AiProvider.LmStudio => NormalizeBaseUrl(LmStudioBaseUrl, DefaultLmStudioUrl),
        AiProvider.Ollama => NormalizeBaseUrl(OllamaBaseUrl, DefaultOllamaUrl),
        _ => string.Empty
    };

    public void SetBaseUrl(AiProvider provider, string? url)
    {
        if (provider == AiProvider.LmStudio)
        {
            LmStudioBaseUrl = NormalizeBaseUrl(url, DefaultLmStudioUrl);
        }
        else if (provider == AiProvider.Ollama)
        {
            OllamaBaseUrl = NormalizeBaseUrl(url, DefaultOllamaUrl);
        }
    }

    public string GetCompletionEndpoint(AiProvider provider) => provider switch
    {
        AiProvider.OpenAi => "https://api.openai.com/v1/responses",
        AiProvider.Claude => "https://api.anthropic.com/v1/messages",
        AiProvider.LmStudio => $"{GetBaseUrl(AiProvider.LmStudio)}/v1/chat/completions",
        AiProvider.Ollama => $"{GetBaseUrl(AiProvider.Ollama)}/v1/chat/completions",
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    private static string NormalizeBaseUrl(string? raw, string fallback)
    {
        var trimmed = raw?.Trim().TrimEnd('/');
        return string.IsNullOrEmpty(trimmed) ? fallback : trimmed;
    }
}

public sealed class AiSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;

    public AiSettingsStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Blitzbild",
            "ai-settings.json");
    }

    public AiSettings Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new AiSettings();
            }

            var json = File.ReadAllText(_filePath);
            var settings = JsonSerializer.Deserialize<AiSettings>(json, JsonOptions) ?? new AiSettings();
            settings.Models = settings.Models is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(settings.Models, StringComparer.OrdinalIgnoreCase);
            return settings;
        }
        catch
        {
            return new AiSettings();
        }
    }

    public void Save(AiSettings settings)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _filePath, overwrite: true);
    }
}
