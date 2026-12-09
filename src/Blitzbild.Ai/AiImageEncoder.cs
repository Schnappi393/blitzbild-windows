using System.Runtime.InteropServices;
using Blitzbild.Core.Files;
using Blitzbild.Imaging;
using SkiaSharp;

namespace Blitzbild.Ai;

public static class AiImageEncoder
{
    private static readonly CompositeImageDecoder Decoder = new();

    public static byte[] EncodeSingleReviewJpeg(string filePath, CancellationToken ct = default)
    {
        var decoded = Decoder.Decode(filePath, 1400, ct)
            ?? throw new AiReviewException("Für dieses Bild lässt sich keine Vorschau erzeugen.");

        using var bitmap = ToSkBitmap(decoded);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 80)
            ?? throw new AiReviewException("JPEG-Vorschau konnte nicht erzeugt werden.");
        return encoded.ToArray();
    }

    public static byte[] BuildComparisonContactSheetJpeg(IReadOnlyList<PhotoItem> photos, CancellationToken ct = default)
    {
        if (photos.Count < 2)
        {
            throw new AiReviewException("Markiere mindestens zwei Varianten.");
        }

        var columns = (int)Math.Ceiling(Math.Sqrt(photos.Count));
        var cell = Math.Min(540, 2300 / columns);
        var rows = (photos.Count + columns - 1) / columns;

        if (cell < 140)
        {
            throw new AiReviewException("Für diesen Vergleich sind die Vorschauen zu klein. Vergleiche eine kleinere Gruppe.");
        }

        var totalW = columns * cell;
        var totalH = rows * cell;
        var surfaceInfo = new SKImageInfo(totalW, totalH, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var surface = SKSurface.Create(surfaceInfo)
            ?? throw new AiReviewException("Vergleichs-Kontaktblatt konnte nicht erstellt werden.");

        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(28, 28, 28));

        using var typeface = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold)
            ?? SKTypeface.Default;
        using var font = new SKFont(typeface, 19);
        using var textPaint = new SKPaint
        {
            Color = SKColors.White,
            IsAntialias = true,
            TextAlign = SKTextAlign.Center
        };
        using var imgPaint = new SKPaint
        {
            IsAntialias = true,
            FilterQuality = SKFilterQuality.High
        };

        for (var i = 0; i < photos.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            var decoded = Decoder.Decode(photos[i].FullPath, cell, ct)
                ?? throw new AiReviewException($"Für „{photos[i].FileName}“ lässt sich keine Vorschau erzeugen.");

            var x = (i % columns) * cell;
            var y = (i / columns) * cell;
            var space = cell - 36f;
            var scale = space / Math.Max(decoded.Width, decoded.Height);
            var w = decoded.Width * scale;
            var h = decoded.Height * scale;
            var dstRect = new SKRect(
                x + (cell - w) / 2f,
                y + 6f + (space - h) / 2f,
                x + (cell - w) / 2f + w,
                y + 6f + (space - h) / 2f + h);

            using var tileBmp = ToSkBitmap(decoded);
            canvas.DrawBitmap(tileBmp, dstRect, imgPaint);

            var label = (i + 1).ToString();
            canvas.DrawText(label, x + cell / 2f, y + cell - 9f, font, textPaint);
        }

        canvas.Flush();
        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Jpeg, 88)
            ?? throw new AiReviewException("Vergleichs-Kontaktblatt konnte nicht als JPEG gespeichert werden.");
        return encoded.ToArray();
    }

    private static SKBitmap ToSkBitmap(DecodedImage decoded)
    {
        var info = new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        if (bitmap.RowBytes == decoded.Stride)
        {
            Marshal.Copy(decoded.Pixels, 0, bitmap.GetPixels(), decoded.Pixels.Length);
        }
        else
        {
            var copyRow = Math.Min(bitmap.RowBytes, decoded.Stride);
            for (var y = 0; y < decoded.Height; y++)
            {
                var dst = IntPtr.Add(bitmap.GetPixels(), y * bitmap.RowBytes);
                Marshal.Copy(decoded.Pixels, y * decoded.Stride, dst, copyRow);
            }
        }
        return bitmap;
    }
}
