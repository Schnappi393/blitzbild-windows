namespace Blitzbild.Imaging;

public readonly record struct ImageCacheKey(
    string FilePath,
    long LastWriteTicksUtc,
    long FileSize,
    int MaxPixels);
