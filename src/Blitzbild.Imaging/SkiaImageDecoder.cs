using System.Runtime.InteropServices;
using SkiaSharp;

namespace Blitzbild.Imaging;

public sealed class SkiaImageDecoder : IImageDecoder
{
    public DecodedImage? Decode(string filePath, int maxPixels, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || maxPixels <= 0)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();

        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.SequentialScan);
            return DecodeFromStream(stream, maxPixels, fallbackExifOrientation: null, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public DecodedImage? DecodeFromBytes(
        byte[] data,
        int maxPixels,
        int? fallbackExifOrientation = null,
        CancellationToken ct = default)
    {
        if (data.Length == 0 || maxPixels <= 0)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();

        try
        {
            using var ms = new MemoryStream(data, writable: false);
            return DecodeFromStream(ms, maxPixels, fallbackExifOrientation, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public DecodedImage? DecodeFromStream(
        Stream stream,
        int maxPixels,
        int? fallbackExifOrientation = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            using var codec = SKCodec.Create(stream);
            if (codec is null)
            {
                return null;
            }

            ct.ThrowIfCancellationRequested();

            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0)
            {
                return null;
            }

            var origin = codec.EncodedOrigin;
            if (origin == SKEncodedOrigin.TopLeft && fallbackExifOrientation is >= 1 and <= 8)
            {
                origin = (SKEncodedOrigin)fallbackExifOrientation.Value;
            }

            var sideways = IsSideways(origin);
            var orientedSrcWidth = sideways ? info.Height : info.Width;
            var orientedSrcHeight = sideways ? info.Width : info.Height;

            var srcLongest = Math.Max(orientedSrcWidth, orientedSrcHeight);
            var targetScale = srcLongest > maxPixels ? (float)maxPixels / srcLongest : 1.0f;

            // Use slightly generous codec scale for native JPEG IDCT downscaling, then finish with crisp resampling.
            var codecScale = targetScale < 1.0f ? Math.Min(1.0f, targetScale * 1.25f) : 1.0f;
            var scaledSize = codecScale < 1.0f
                ? codec.GetScaledDimensions(codecScale)
                : new SKSizeI(info.Width, info.Height);

            var decodeInfo = new SKImageInfo(
                Math.Max(1, scaledSize.Width),
                Math.Max(1, scaledSize.Height),
                SKColorType.Bgra8888,
                SKAlphaType.Premul);

            using var decodedBitmap = new SKBitmap(decodeInfo);
            var result = codec.GetPixels(decodeInfo, decodedBitmap.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                return null;
            }

            ct.ThrowIfCancellationRequested();

            var orientedBitmapWidth = sideways ? decodedBitmap.Height : decodedBitmap.Width;
            var orientedBitmapHeight = sideways ? decodedBitmap.Width : decodedBitmap.Height;

            int dstWidth;
            int dstHeight;
            if (srcLongest > maxPixels)
            {
                dstWidth = Math.Max(1, (int)Math.Round(orientedSrcWidth * targetScale));
                dstHeight = Math.Max(1, (int)Math.Round(orientedSrcHeight * targetScale));
            }
            else
            {
                dstWidth = orientedSrcWidth;
                dstHeight = orientedSrcHeight;
            }

            // Fast path: no orientation transform and dimensions already match.
            if (origin == SKEncodedOrigin.TopLeft &&
                decodedBitmap.Width == dstWidth &&
                decodedBitmap.Height == dstHeight)
            {
                return CopyPixels(decodedBitmap);
            }

            var finalInfo = new SKImageInfo(dstWidth, dstHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var finalBitmap = new SKBitmap(finalInfo);
            using var canvas = new SKCanvas(finalBitmap);
            canvas.Clear(SKColors.Transparent);

            canvas.Scale((float)dstWidth / orientedBitmapWidth, (float)dstHeight / orientedBitmapHeight);
            ApplyOrientationTransform(canvas, origin, orientedBitmapWidth, orientedBitmapHeight);

            using var paint = new SKPaint
            {
                IsAntialias = true,
                FilterQuality = maxPixels >= 1600 ? SKFilterQuality.High : SKFilterQuality.Medium
            };
            canvas.DrawBitmap(decodedBitmap, 0, 0, paint);
            canvas.Flush();

            ct.ThrowIfCancellationRequested();

            return CopyPixels(finalBitmap);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static DecodedImage CopyPixels(SKBitmap bitmap)
    {
        var byteCount = checked(bitmap.RowBytes * bitmap.Height);
        var pixels = new byte[byteCount];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, byteCount);
        return new DecodedImage(pixels, bitmap.Width, bitmap.Height, bitmap.RowBytes);
    }

    private static bool IsSideways(SKEncodedOrigin origin) => origin is
        SKEncodedOrigin.LeftTop or
        SKEncodedOrigin.RightTop or
        SKEncodedOrigin.RightBottom or
        SKEncodedOrigin.LeftBottom;

    private static void ApplyOrientationTransform(SKCanvas canvas, SKEncodedOrigin origin, int orientedWidth, int orientedHeight)
    {
        switch (origin)
        {
            case SKEncodedOrigin.TopLeft:
                break;
            case SKEncodedOrigin.TopRight:
                canvas.Translate(orientedWidth, 0);
                canvas.Scale(-1, 1);
                break;
            case SKEncodedOrigin.BottomRight:
                canvas.Translate(orientedWidth, orientedHeight);
                canvas.Scale(-1, -1);
                break;
            case SKEncodedOrigin.BottomLeft:
                canvas.Translate(0, orientedHeight);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.LeftTop:
                canvas.Scale(-1, 1);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightTop:
                canvas.Translate(orientedWidth, 0);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom:
                canvas.Translate(orientedWidth, orientedHeight);
                canvas.Scale(-1, 1);
                canvas.RotateDegrees(270);
                break;
            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, orientedHeight);
                canvas.RotateDegrees(270);
                break;
        }
    }
}
