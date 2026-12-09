using Blitzbild.Core.Files;

namespace Blitzbild.Imaging;

/// <summary>
/// Unified image decoder routing standard formats to SkiaSharp, camera RAWs to embedded-JPEG extraction,
/// and HEIC/HEIF/AVIF to Magick.NET.
/// </summary>
public sealed class CompositeImageDecoder : IImageDecoder
{
    private readonly SkiaImageDecoder _skia = new();
    private readonly HeifImageDecoder _heif = new();

    public DecodedImage? Decode(string filePath, int maxPixels, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || maxPixels <= 0)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();
        var ext = Path.GetExtension(filePath);

        if (ImageCatalog.IsRawExtension(ext))
        {
            var preview = RawPreviewExtractor.TryExtractPreview(filePath, ct);
            if (preview is not null)
            {
                var decodedRaw = _skia.DecodeFromBytes(preview.JpegBytes, maxPixels, preview.FallbackExifOrientation, ct);
                if (decodedRaw is not null)
                {
                    return decodedRaw;
                }
            }

            return _skia.Decode(filePath, maxPixels, ct);
        }

        if (ImageCatalog.IsHeifExtension(ext))
        {
            return _heif.Decode(filePath, maxPixels, ct);
        }

        return _skia.Decode(filePath, maxPixels, ct) ?? _heif.Decode(filePath, maxPixels, ct);
    }
}
