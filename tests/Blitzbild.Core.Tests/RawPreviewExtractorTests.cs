using System.Buffers.Binary;
using Blitzbild.Imaging;
using ImageMagick;
using SkiaSharp;

namespace Blitzbild.Core.Tests;

public sealed class RawPreviewExtractorTests
{
    private static byte[] CreateJpeg(int width, int height, SKColor color)
    {
        using var bmp = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(color);
        using var paint = new SKPaint { Color = SKColors.White, StrokeWidth = 4 };
        for (var x = 0; x < width; x += 24)
        {
            canvas.DrawLine(x, 0, x + 16, height, paint);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    [Fact]
    public void ExtractsAndAutoOrientsSyntheticTiffDngPreview()
    {
        var path = Path.Combine(Path.GetTempPath(), "blitzbild-syn-" + Guid.NewGuid().ToString("N") + ".dng");
        try
        {
            var jpeg = CreateJpeg(600, 400, SKColors.Coral);
            // Build minimal Little-Endian TIFF with IFD0 (Orientation=6 [RightTop], JPEGInterchangeFormat=0x0201, Length=0x0202)
            // Header (8) + IFD count (2) + 3 entries (36) + nextIFD (4) = 50 bytes -> JPEG at offset 64
            const uint jpegOffset = 64;
            var fileBytes = new byte[jpegOffset + jpeg.Length];
            fileBytes[0] = (byte)'I';
            fileBytes[1] = (byte)'I';
            BinaryPrimitives.WriteUInt16LittleEndian(fileBytes.AsSpan(2, 2), 42);
            BinaryPrimitives.WriteUInt32LittleEndian(fileBytes.AsSpan(4, 4), 8);

            // IFD0 at offset 8: 3 entries
            BinaryPrimitives.WriteUInt16LittleEndian(fileBytes.AsSpan(8, 2), 3);

            void WriteEntry(int index, ushort tag, ushort type, uint count, uint value)
            {
                var off = 10 + index * 12;
                BinaryPrimitives.WriteUInt16LittleEndian(fileBytes.AsSpan(off, 2), tag);
                BinaryPrimitives.WriteUInt16LittleEndian(fileBytes.AsSpan(off + 2, 2), type);
                BinaryPrimitives.WriteUInt32LittleEndian(fileBytes.AsSpan(off + 4, 4), count);
                BinaryPrimitives.WriteUInt32LittleEndian(fileBytes.AsSpan(off + 8, 4), value);
            }

            WriteEntry(0, 0x0112, 3, 1, 6); // Orientation = 6 (90 deg CW -> 400x600)
            WriteEntry(1, 0x0201, 4, 1, jpegOffset);
            WriteEntry(2, 0x0202, 4, 1, (uint)jpeg.Length);

            Buffer.BlockCopy(jpeg, 0, fileBytes, (int)jpegOffset, jpeg.Length);
            File.WriteAllBytes(path, fileBytes);

            var decoder = new CompositeImageDecoder();
            var decoded = decoder.Decode(path, maxPixels: 800);

            Assert.NotNull(decoded);
            Assert.Equal(400, decoded!.Width);
            Assert.Equal(600, decoded.Height);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ExtractsSyntheticFujifilmRafPreview()
    {
        var path = Path.Combine(Path.GetTempPath(), "blitzbild-syn-" + Guid.NewGuid().ToString("N") + ".raf");
        try
        {
            var jpeg = CreateJpeg(500, 350, SKColors.SeaGreen);
            const uint offset = 128;
            var fileBytes = new byte[offset + jpeg.Length];
            "FUJIFILMCCD-RAW "u8.CopyTo(fileBytes);
            BinaryPrimitives.WriteUInt32BigEndian(fileBytes.AsSpan(84, 4), offset);
            BinaryPrimitives.WriteUInt32BigEndian(fileBytes.AsSpan(88, 4), (uint)jpeg.Length);
            Buffer.BlockCopy(jpeg, 0, fileBytes, (int)offset, jpeg.Length);
            File.WriteAllBytes(path, fileBytes);

            var decoder = new CompositeImageDecoder();
            var decoded = decoder.Decode(path, maxPixels: 800);

            Assert.NotNull(decoded);
            Assert.Equal(500, decoded!.Width);
            Assert.Equal(350, decoded.Height);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void HeifDecoderDecodesMagickImageCleanly()
    {
        var heifSupported = MagickFormatInfo.Create(MagickFormat.Heic)?.SupportsReading ?? false;
        Assert.True(heifSupported);

        var path = Path.Combine(Path.GetTempPath(), "blitzbild-magick-" + Guid.NewGuid().ToString("N") + ".tif");
        try
        {
            using (var img = new MagickImage(MagickColors.SteelBlue, 1200, 800))
            {
                img.Write(path, MagickFormat.Tiff);
            }

            var decoder = new HeifImageDecoder();
            var decoded = decoder.Decode(path, maxPixels: 600);

            Assert.NotNull(decoded);
            Assert.Equal(600, decoded!.Width);
            Assert.Equal(400, decoded.Height);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
