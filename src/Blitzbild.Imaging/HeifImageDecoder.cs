using ImageMagick;

namespace Blitzbild.Imaging;

/// <summary>
/// Decodes HEIC, HEIF, AVIF, and fallback formats via Magick.NET-Q8-x64.
/// </summary>
public sealed class HeifImageDecoder : IImageDecoder
{
    public DecodedImage? Decode(string filePath, int maxPixels, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || maxPixels <= 0 || !File.Exists(filePath))
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();

        try
        {
            using var image = new MagickImage(filePath);
            ct.ThrowIfCancellationRequested();

            image.AutoOrient();

            var longest = Math.Max(image.Width, image.Height);
            if (longest > (uint)maxPixels)
            {
                image.Resize(new MagickGeometry((uint)maxPixels, (uint)maxPixels)
                {
                    Greater = true
                });
            }

            ct.ThrowIfCancellationRequested();

            var width = (int)image.Width;
            var height = (int)image.Height;
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            using var pixels = image.GetPixelsUnsafe();
            var bgra = pixels.ToByteArray(PixelMapping.BGRA);
            if (bgra is null || bgra.Length < width * height * 4)
            {
                return null;
            }

            if (image.HasAlpha)
            {
                for (var i = 0; i < bgra.Length; i += 4)
                {
                    var a = bgra[i + 3];
                    if (a == 255) continue;
                    if (a == 0)
                    {
                        bgra[i] = 0;
                        bgra[i + 1] = 0;
                        bgra[i + 2] = 0;
                    }
                    else
                    {
                        bgra[i] = (byte)((bgra[i] * a + 127) / 255);
                        bgra[i + 1] = (byte)((bgra[i + 1] * a + 127) / 255);
                        bgra[i + 2] = (byte)((bgra[i + 2] * a + 127) / 255);
                    }
                }
            }

            return new DecodedImage(bgra, width, height, width * 4);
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
}
