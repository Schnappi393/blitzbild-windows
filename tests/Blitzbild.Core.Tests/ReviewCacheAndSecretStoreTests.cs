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

            ReviewCacheStore.Save(item, AiProvider.Gemini, "gemini-2.5-flash", verdict, cacheDir);

            var hit = ReviewCacheStore.TryLoad(item, AiProvider.Gemini, "gemini-2.5-flash", cacheDir);
            Assert.NotNull(hit);
            Assert.Equal(verdict.Reason, hit!.Reason);

            Assert.Null(ReviewCacheStore.TryLoad(item, AiProvider.Gemini, "gemini-2.5-pro", cacheDir));
            Assert.Null(ReviewCacheStore.TryLoad(item with { FileSize = 4096 }, AiProvider.Gemini, "gemini-2.5-flash", cacheDir));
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
}
