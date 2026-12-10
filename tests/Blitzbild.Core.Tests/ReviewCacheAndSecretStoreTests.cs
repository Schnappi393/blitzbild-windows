using Blitzbild.Ai;
using Blitzbild.Core.Files;

namespace Blitzbild.Core.Tests;

public sealed class ReviewCacheAndSecretStoreTests
{
    [Fact]
    public void ReviewCacheRoundTripsAndInvalidatesOnSizeOrModelChange()
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), "blitzbild-rcache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var mtime = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
            var item = new PhotoItem("/tmp/a.jpg", "a.jpg", "a", mtime, 2048);
            var verdict = new PhotoVerdict(80, 75, 85, 70, "Starker Ausdruck. Gute Tiefenstaffelung.");

            ReviewCacheStore.Save(item, AiProvider.Gemini, "gemini-3.5-flash-lite", verdict, cacheDir);

            var hit = ReviewCacheStore.TryLoad(item, AiProvider.Gemini, "gemini-3.5-flash-lite", cacheDir);
            Assert.NotNull(hit);
            Assert.Equal(verdict.Reason, hit!.Reason);

            Assert.Null(ReviewCacheStore.TryLoad(item, AiProvider.Gemini, "gemini-3.8-flash", cacheDir));
            Assert.Null(ReviewCacheStore.TryLoad(item with { FileSize = 4096 }, AiProvider.Gemini, "gemini-3.5-flash-lite", cacheDir));
        }
        finally
        {
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, recursive: true);
        }
    }

    [Fact]
    public void SecretStoreEncryptsWritesReadsAndDeletesKeys()
    {
        var secretPath = Path.Combine(Path.GetTempPath(), "blitzbild-sec-" + Guid.NewGuid().ToString("N"), "secrets.dat");
        try
        {
            var store = new DpapiSecretStore(secretPath);
            Assert.Null(store.ReadKey(AiProvider.Gemini));

            const string testSecret = "AIzaTestSecretValue987654";
            store.WriteKey(AiProvider.Gemini, testSecret);

            var rawFileText = File.ReadAllText(secretPath);
            Assert.DoesNotContain(testSecret, rawFileText);
            Assert.Equal(testSecret, store.ReadKey(AiProvider.Gemini));

            store.DeleteKey(AiProvider.Gemini);
            Assert.Null(store.ReadKey(AiProvider.Gemini));
        }
        finally
        {
            var dir = Path.GetDirectoryName(secretPath);
            if (dir is not null && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void AiSettingsStoreMigratesRetiredLegacyGeminiModelOnLoad()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "blitzbild-aisettings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsPath = Path.Combine(tempDir, "ai-settings.json");
            File.WriteAllText(settingsPath, """
                {
                  "Models": {
                    "Gemini": "gemini-2.5-flash"
                  }
                }
                """);

            var store = new AiSettingsStore(settingsPath);
            var loaded = store.Load();

            Assert.Equal("gemini-3.5-flash-lite", loaded.GetModel(AiProvider.Gemini));

            var persistedJson = File.ReadAllText(settingsPath);
            Assert.Contains("gemini-3.5-flash-lite", persistedJson, StringComparison.Ordinal);
            Assert.DoesNotContain("gemini-2.5-flash", persistedJson, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void AiSettingsStoreRoundTripsLocalBaseUrlsAndPreferredProvider()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "blitzbild-localprefs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsPath = Path.Combine(tempDir, "ai-settings.json");
            var store = new AiSettingsStore(settingsPath);
            var settings = new AiSettings
            {
                PreferredLlmProvider = AiProvider.Ollama
            };
            settings.SetBaseUrl(AiProvider.Ollama, "http://192.168.1.50:11434/");
            settings.SetBaseUrl(AiProvider.LmStudio, "http://127.0.0.1:4321");
            settings.SetModel(AiProvider.Ollama, "qwen3-vl:8b");
            store.Save(settings);

            var reloaded = store.Load();
            Assert.Equal(AiProvider.Ollama, reloaded.PreferredLlmProvider);
            Assert.Equal("http://192.168.1.50:11434", reloaded.GetBaseUrl(AiProvider.Ollama));
            Assert.Equal("http://127.0.0.1:4321", reloaded.GetBaseUrl(AiProvider.LmStudio));
            Assert.Equal("qwen3-vl:8b", reloaded.GetModel(AiProvider.Ollama));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
