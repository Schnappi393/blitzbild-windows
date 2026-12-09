using Blitzbild.Imaging;
using SkiaSharp;

namespace Blitzbild.Core.Tests;

public sealed class DiskThumbnailCacheTests
{
    [Fact]
    public void RoundTrips800PxThumbnailAndInvalidatesOnFileSizeChange()
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), "blitzbild-dthumb-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new DiskThumbnailCache(cacheDir);
            var key = new ImageCacheKey("/tmp/photo.cr3", 123456L, 25000000L, 800);

            using var bmp = new SKBitmap(800, 533, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.Goldenrod);
            }
            var bytes = new byte[bmp.RowBytes * bmp.Height];
            System.Runtime.InteropServices.Marshal.Copy(bmp.GetPixels(), bytes, 0, bytes.Length);
            var decoded = new DecodedImage(bytes, bmp.Width, bmp.Height, bmp.RowBytes);

            cache.Save(key, decoded);

            var loaded = cache.TryLoad(key);
            Assert.NotNull(loaded);
            Assert.Equal(800, loaded!.Width);
            Assert.Equal(533, loaded.Height);

            Assert.Null(cache.TryLoad(key with { FileSize = 25000001L }));
            Assert.Null(cache.TryLoad(key with { MaxPixels = 1600 }));
        }
        finally
        {
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, recursive: true);
        }
    }
}
