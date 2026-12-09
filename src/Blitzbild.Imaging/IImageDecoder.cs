namespace Blitzbild.Imaging;

public interface IImageDecoder
{
    DecodedImage? Decode(string filePath, int maxPixels, CancellationToken ct = default);
}
