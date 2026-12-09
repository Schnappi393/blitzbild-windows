using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace Blitzbild.Imaging;

/// <summary>
/// L2 disk thumbnail cache for 800-px contact-sheet thumbnails, speeding up re-opening large RAW/HEIC folders.
/// </summary>
public sealed class DiskThumbnailCache
{
    public const int CachedThumbnailMaxPixels = 800;

    private readonly string _cacheDirectory;
    private readonly long _maxBytes;
    private readonly SkiaImageDecoder _jpegDecoder = new();
    private int _writesSincePrune;

    public DiskThumbnailCache(string? cacheDirectory = null, long maxBytes = 256L * 1024 * 1024)
    {
        _cacheDirectory = cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Blitzbild",
            "Cache",
            "Thumbs");
        _maxBytes = maxBytes;
    }

    public string CacheDirectory => _cacheDirectory;

    public string GetEntryPath(ImageCacheKey key)
    {
        var raw = $"{key.FilePath}|{key.LastWriteTicksUtc}|{key.FileSize}|{key.MaxPixels}";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
        return Path.Combine(_cacheDirectory, $"{hash}.jpg");
    }

    public DecodedImage? TryLoad(ImageCacheKey key, CancellationToken ct = default)
    {
        if (key.MaxPixels != CachedThumbnailMaxPixels)
        {
            return null;
        }

        var path = GetEntryPath(key);
        if (!File.Exists(path))
        {
            return null;
        }

        var decoded = _jpegDecoder.Decode(path, CachedThumbnailMaxPixels, ct);
        if (decoded is not null)
        {
            try
            {
                File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
            }
            catch
            {
                // Best effort LRU timestamp update.
            }
        }

        return decoded;
    }

    public void Save(ImageCacheKey key, DecodedImage decoded)
    {
        if (key.MaxPixels != CachedThumbnailMaxPixels)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            var targetPath = GetEntryPath(key);
            if (File.Exists(targetPath))
            {
                return;
            }

            var info = new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            if (bitmap.RowBytes == decoded.Stride)
            {
                Marshal.Copy(decoded.Pixels, 0, bitmap.GetPixels(), decoded.Pixels.Length);
            }
            else
            {
                var copyRow = Math.Min(bitmap.RowBytes, decoded.Stride);
                for (var y = 0; y < decoded.Height; y++)
                {
                    Marshal.Copy(decoded.Pixels, y * decoded.Stride, IntPtr.Add(bitmap.GetPixels(), y * bitmap.RowBytes), copyRow);
                }
            }

            using var img = SKImage.FromBitmap(bitmap);
            using var encoded = img.Encode(SKEncodedImageFormat.Jpeg, 82);
            if (encoded is null)
            {
                return;
            }

            var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                encoded.SaveTo(fs);
            }
            File.Move(tempPath, targetPath, overwrite: true);

            if (Interlocked.Increment(ref _writesSincePrune) % 32 == 0)
            {
                PruneIfNeeded();
            }
        }
        catch
        {
            // Disk cache writes are strictly best-effort.
        }
    }

    private void PruneIfNeeded()
    {
        try
        {
            var dir = new DirectoryInfo(_cacheDirectory);
            if (!dir.Exists) return;

            var files = dir.GetFiles("*.jpg");
            long total = files.Sum(f => f.Length);
            if (total <= _maxBytes) return;

            foreach (var file in files.OrderBy(f => f.LastAccessTimeUtc))
            {
                if (total <= _maxBytes * 8 / 10) break;
                var len = file.Length;
                file.Delete();
                total -= len;
            }
        }
        catch
        {
            // Ignore cleanup race conditions.
        }
    }
}
