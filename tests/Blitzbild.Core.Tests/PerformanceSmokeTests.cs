using Blitzbild.Core.Files;
using Blitzbild.Imaging;
using SkiaSharp;

namespace Blitzbild.Core.Tests;

public sealed class PerformanceSmokeTests
{
    [Fact]
    public async Task LoadsFiftyImagesConcurrentlyWithBoundedCache()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blitzbild-perf-" + Guid.NewGuid().ToString("N"));
        var thumbDir = Path.Combine(dir, ".cache");
        Directory.CreateDirectory(dir);

        try
        {
            for (var i = 0; i < 50; i++)
            {
                var path = Path.Combine(dir, $"IMG_{i + 1:D3}.jpg");
                using var bmp = new SKBitmap(1200, 800);
                using var canvas = new SKCanvas(bmp);
                canvas.Clear(new SKColor((byte)(i * 4), 100, (byte)(255 - i * 4)));
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 80);
                using var fs = File.OpenWrite(path);
                data.SaveTo(fs);
            }

            var catalog = ImageCatalog.ScanFolder(dir);
            Assert.Equal(50, catalog.Count);

            const long maxCacheBytes = 16L * 1024 * 1024;
            var diskCache = new DiskThumbnailCache(thumbDir);
            using var loader = new PrioritizedImageLoader(
                new CompositeImageDecoder(),
                decodedCacheMaxBytes: maxCacheBytes,
                diskCache: diskCache);

            var tasks = catalog.Select(p =>
                loader.LoadAsync(
                    new ImageCacheKey(p.FullPath, p.LastWriteTimeUtc.Ticks, p.FileSize, 800),
                    ImageLoadPriority.GridVisible)).ToArray();

            var results = await Task.WhenAll(tasks);
            Assert.All(results, r =>
            {
                Assert.NotNull(r);
                Assert.Equal(800, r!.Width);
                Assert.Equal(533, r.Height);
            });
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
