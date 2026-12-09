using Blitzbild.Imaging;
using SkiaSharp;

namespace Blitzbild.Core.Tests;

public sealed class SkiaImageDecoderTests
{
    [Fact]
    public void DecodesAndScalesLargeJpegToMaxPixels()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "blitzbild-dec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var jpegPath = Path.Combine(tempDir, "sample.jpg");

        try
        {
            using (var bmp = new SKBitmap(2400, 1600))
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.CornflowerBlue);
                using var img = SKImage.FromBitmap(bmp);
                using var data = img.Encode(SKEncodedImageFormat.Jpeg, 90);
                using var fs = File.OpenWrite(jpegPath);
                data.SaveTo(fs);
            }

            var decoder = new SkiaImageDecoder();
            var decoded = decoder.Decode(jpegPath, maxPixels: 800);

            Assert.NotNull(decoded);
            Assert.Equal(800, decoded!.Width);
            Assert.Equal(533, decoded.Height);
            Assert.Equal(decoded.Stride * decoded.Height, decoded.Pixels.Length);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ReturnsNullForCorruptFile()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), "blitzbild-bad-" + Guid.NewGuid().ToString("N") + ".jpg");
        File.WriteAllText(tempFile, "not a jpeg");
        try
        {
            var decoder = new SkiaImageDecoder();
            var decoded = decoder.Decode(tempFile, maxPixels: 800);
            Assert.Null(decoded);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}
