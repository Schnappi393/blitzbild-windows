using Blitzbild.Vision;

namespace Blitzbild.Core.Tests;

public sealed class VisionCacheStoreTests
{
    [Fact]
    public void RoundTripsVisionCacheEntries()
    {
        var tempCacheDir = Path.Combine(Path.GetTempPath(), "blitzbild-vcache-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(Path.GetTempPath(), "sample-vision-folder");

        try
        {
            var entries = new Dictionary<string, VisionCacheEntry>
            {
                ["IMG_1.jpg"] = new(
                    ModifiedTicksUtc: 123456789L,
                    FileSize: 4096,
                    UsedOnnx: true,
                    Metrics: new CompositionMetrics(0.72, 0.64, 6.4),
                    Technical: new TechnicalMetrics(78.5, 340.2, 0.48, 0.01, 0.02, false, ExposureStatus.Ok))
            };

            VisionCacheStore.Save(folder, entries, tempCacheDir);
            var loaded = VisionCacheStore.Load(folder, tempCacheDir);

            Assert.Single(loaded);
            Assert.True(loaded["IMG_1.jpg"].UsedOnnx);
            Assert.Equal(6.4, loaded["IMG_1.jpg"].Metrics.Aesthetic);
            Assert.Equal(78.5, loaded["IMG_1.jpg"].Technical.SharpnessScore);
        }
        finally
        {
            if (Directory.Exists(tempCacheDir))
            {
                Directory.Delete(tempCacheDir, recursive: true);
            }
        }
    }
}
