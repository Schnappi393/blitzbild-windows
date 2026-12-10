using System.Text.Json;
using Blitzbild.Core.Diagnostics;

namespace Blitzbild.Ai;

public sealed class AiSettings
{
    public const string DefaultGeminiBaseUrl = "https://generativelanguage.googleapis.com";
    public const string DefaultOllamaBaseUrl = "http://127.0.0.1:11434";
    public const string DefaultLmStudioBaseUrl = "http://127.0.0.1:1234";

    public Dictionary<string, string> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> BaseUrls { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public AiProvider PreferredLlmProvider { get; set; } = AiProvider.Gemini;

    public string GetModel(AiProvider provider)
    {
        if (Models.TryGetValue(provider.DisplayName(), out var custom) &&
            !string.IsNullOrWhiteSpace(custom) &&
            (provider != AiProvider.Gemini || !AiProviderMetadata.IsRetiredLegacyModel(custom)))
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

    public string GetBaseUrl(AiProvider provider)
    {
        if (provider == AiProvider.Gemini)
        {
            return DefaultGeminiBaseUrl;
        }

        if (BaseUrls.TryGetValue(provider.DisplayName(), out var custom) &&
            !string.IsNullOrWhiteSpace(custom))
        {
            return custom.Trim().TrimEnd('/');
        }

        return provider.DefaultBaseUrl();
    }

    public void SetBaseUrl(AiProvider provider, string? baseUrl)
    {
        if (provider == AiProvider.Gemini)
        {
            return;
        }

        var trimmed = baseUrl?.Trim().TrimEnd('/') ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            BaseUrls.Remove(provider.DisplayName());
        }
        else
        {
            BaseUrls[provider.DisplayName()] = trimmed;
        }
    }

    public string GetCompletionEndpoint(AiProvider provider, string? model = null)
    {
        if (provider == AiProvider.Gemini)
        {
            var resolvedModel = string.IsNullOrWhiteSpace(model) ? GetModel(provider) : model.Trim();
            return $"{DefaultGeminiBaseUrl}/v1beta/models/{Uri.EscapeDataString(resolvedModel)}:generateContent";
        }

        return $"{GetBaseUrl(provider)}/v1/chat/completions";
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
            settings.BaseUrls = settings.BaseUrls is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(settings.BaseUrls, StringComparer.OrdinalIgnoreCase);

            var geminiKey = AiProvider.Gemini.DisplayName();
            if (settings.Models.TryGetValue(geminiKey, out var configured) &&
                AiProviderMetadata.IsRetiredLegacyModel(configured))
            {
                var migrated = AiProvider.Gemini.DefaultModel();
                settings.Models[geminiKey] = migrated;
                AppDiagnostics.Info(
                    "Gemini",
                    $"Veraltetes Gemini-Modell '{configured}' automatisch auf '{migrated}' aktualisiert.");
                try
                {
                    Save(settings);
                }
                catch
                {
                    // Persistence failure during migration must not block loading settings.
                }
            }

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
