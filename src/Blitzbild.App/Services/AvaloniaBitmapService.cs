using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Blitzbild.Core.Files;
using Blitzbild.Imaging;

namespace Blitzbild.App.Services;

public sealed class BitmapLease : IDisposable
{
    private int _refCount;
    private int _disposed;

    public BitmapLease(WriteableBitmap bitmap, long byteSize)
    {
        Bitmap = bitmap;
        ByteSize = byteSize;
        _refCount = 1;
    }

    public WriteableBitmap Bitmap { get; }
    public long ByteSize { get; }

    public BitmapLease Acquire()
    {
        while (true)
        {
            var current = Volatile.Read(ref _refCount);
            if (current <= 0)
            {
                throw new ObjectDisposedException(nameof(BitmapLease));
            }

            if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
            {
                return this;
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _refCount) == 0 &&
            Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Bitmap.Dispose();
        }
    }
}

public sealed class AvaloniaBitmapService : IDisposable
{
    private readonly PrioritizedImageLoader _loader;
    private readonly LruByteCache<ImageCacheKey, BitmapLease> _bitmapCache;
    private readonly object _createGate = new();
    private bool _disposed;

    public AvaloniaBitmapService(
        long bitmapCacheMaxBytes = 256L * 1024 * 1024,
        long decodedCacheMaxBytes = 192L * 1024 * 1024)
    {
        _loader = new PrioritizedImageLoader(
            new CompositeImageDecoder(),
            decodedCacheMaxBytes,
            diskCache: new DiskThumbnailCache());
        _bitmapCache = new LruByteCache<ImageCacheKey, BitmapLease>(
            bitmapCacheMaxBytes,
            lease => lease.ByteSize,
            lease => lease.Dispose());
    }

    public static ImageCacheKey CreateKey(PhotoItem photo, int maxPixels) =>
        new(photo.FullPath, photo.LastWriteTimeUtc.Ticks, photo.FileSize, maxPixels);

    public BitmapLease? TryGetCached(ImageCacheKey key)
    {
        if (_disposed)
        {
            return null;
        }

        if (_bitmapCache.TryGet(key, out var existing))
        {
            try
            {
                return existing.Acquire();
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }

        if (_loader.TryGetDecoded(key, out var decoded))
        {
            return StoreAndAcquire(key, decoded);
        }

        return null;
    }

    public async Task<BitmapLease?> GetOrLoadAsync(
        ImageCacheKey key,
        ImageLoadPriority priority,
        CancellationToken ct = default)
    {
        if (_disposed)
        {
            return null;
        }

        var cached = TryGetCached(key);
        if (cached is not null)
        {
            return cached;
        }

        var decoded = await _loader.LoadAsync(key, priority, ct);
        if (decoded is null || ct.IsCancellationRequested || _disposed)
        {
            return null;
        }

        return StoreAndAcquire(key, decoded);
    }

    public void PreloadNeighbors(IReadOnlyList<PhotoItem> items, int currentIndex, int maxPixels)
    {
        if (_disposed || items.Count == 0 || currentIndex < 0)
        {
            return;
        }

        _loader.CancelPreloads();

        ReadOnlySpan<int> offsets = [1, 2, -1, 3, -2];
        foreach (var offset in offsets)
        {
            var idx = currentIndex + offset;
            if ((uint)idx < (uint)items.Count)
            {
                var key = CreateKey(items[idx], maxPixels);
                if (!_bitmapCache.TryGet(key, out _))
                {
                    _loader.Preload(key, ImageLoadPriority.DetailPreload);
                }
            }
        }
    }

    public void PreloadGridRange(IReadOnlyList<PhotoItem> items, int startIndex, int count, int maxPixels = 800)
    {
        if (_disposed || items.Count == 0 || count <= 0)
        {
            return;
        }

        var end = Math.Min(items.Count, startIndex + count);
        for (var i = Math.Max(0, startIndex); i < end; i++)
        {
            var key = CreateKey(items[i], maxPixels);
            if (!_bitmapCache.TryGet(key, out _))
            {
                _loader.Preload(key, ImageLoadPriority.GridVisible);
            }
        }
    }

    public void Clear()
    {
        _loader.ClearCache();
        _bitmapCache.Clear();
    }

    private BitmapLease? StoreAndAcquire(ImageCacheKey key, DecodedImage decoded)
    {
        lock (_createGate)
        {
            if (_disposed)
            {
                return null;
            }

            if (_bitmapCache.TryGet(key, out var existing))
            {
                try
                {
                    return existing.Acquire();
                }
                catch (ObjectDisposedException)
                {
                    // Re-create below.
                }
            }

            var bitmap = CreateWriteableBitmap(decoded);
            var lease = new BitmapLease(bitmap, decoded.ByteSize);
            // Cache owns the initial ref; return an acquired lease for the caller.
            var callerLease = lease.Acquire();
            _bitmapCache.Set(key, lease);
            return callerLease;
        }
    }

    private static WriteableBitmap CreateWriteableBitmap(DecodedImage decoded)
    {
        var wb = new WriteableBitmap(
            new PixelSize(decoded.Width, decoded.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using var fb = wb.Lock();
        if (fb.RowBytes == decoded.Stride)
        {
            Marshal.Copy(decoded.Pixels, 0, fb.Address, decoded.Pixels.Length);
        }
        else
        {
            var copyRowBytes = Math.Min(fb.RowBytes, decoded.Stride);
            for (var y = 0; y < decoded.Height; y++)
            {
                var srcOffset = y * decoded.Stride;
                var dstPtr = IntPtr.Add(fb.Address, y * fb.RowBytes);
                Marshal.Copy(decoded.Pixels, srcOffset, dstPtr, copyRowBytes);
            }
        }

        return wb;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _loader.Dispose();
        _bitmapCache.Clear();
    }
}
