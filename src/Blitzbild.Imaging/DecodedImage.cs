namespace Blitzbild.Imaging;

public sealed class DecodedImage
{
    public DecodedImage(byte[] pixels, int width, int height, int stride)
    {
        Pixels = pixels;
        Width = width;
        Height = height;
        Stride = stride;
    }

    public byte[] Pixels { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public long ByteSize => Pixels.LongLength;
}
