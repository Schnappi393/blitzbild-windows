using Blitzbild.Imaging;

namespace Blitzbild.Core.Tests;

public sealed class LruByteCacheTests
{
    [Fact]
    public void EvictsLeastRecentlyUsedWhenBudgetExceeded()
    {
        var evicted = new List<string>();
        var cache = new LruByteCache<string, byte[]>(
            maxBytes: 20,
            arr => arr.Length,
            arr => evicted.Add($"len:{arr.Length}"));

        cache.Set("a", new byte[10]);
        cache.Set("b", new byte[10]);

        // Touch "a" so "b" becomes least recently used.
        Assert.True(cache.TryGet("a", out _));

        cache.Set("c", new byte[10]);

        Assert.True(cache.TryGet("a", out _));
        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("c", out _));
        Assert.Equal(20, cache.CurrentBytes);
        Assert.Single(evicted);
    }

    [Fact]
    public void OversizedEntryTriggersOnEvictedWithoutCorruptingBudget()
    {
        var evictedCount = 0;
        var cache = new LruByteCache<string, byte[]>(
            maxBytes: 10,
            arr => arr.Length,
            _ => evictedCount++);

        cache.Set("huge", new byte[50]);

        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.CurrentBytes);
        Assert.Equal(1, evictedCount);
    }
}
