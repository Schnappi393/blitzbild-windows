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

            ReviewCacheStore.Save(item, AiProvider.OpenAi, "gpt-5.4", verdict, cacheDir);

            var hit = ReviewCacheStore.TryLoad(item, AiProvider.OpenAi, "gpt-5.4", cacheDir);
            Assert.NotNull(hit);
            Assert.Equal(verdict.Reason, hit!.Reason);

            Assert.Null(ReviewCacheStore.TryLoad(item, AiProvider.OpenAi, "gpt-5.4-mini", cacheDir));
            Assert.Null(ReviewCacheStore.TryLoad(item with { FileSize = 4096 }, AiProvider.OpenAi, "gpt-5.4", cacheDir));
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
            Assert.Null(store.ReadKey(AiProvider.OpenAi));

            const string testSecret = "sk-test-secret-value-987654";
            store.WriteKey(AiProvider.OpenAi, testSecret);
            store.WriteKey(AiProvider.Claude, "sk-ant-test-123456");

            var rawFileText = File.ReadAllText(secretPath);
            Assert.DoesNotContain(testSecret, rawFileText);
            Assert.Equal(testSecret, store.ReadKey(AiProvider.OpenAi));
            Assert.Equal("sk-ant-test-123456", store.ReadKey(AiProvider.Claude));

            store.DeleteKey(AiProvider.OpenAi);
            Assert.Null(store.ReadKey(AiProvider.OpenAi));
            Assert.Equal("sk-ant-test-123456", store.ReadKey(AiProvider.Claude));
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
