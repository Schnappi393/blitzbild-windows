namespace Blitzbild.Imaging;

public sealed class LruByteCache<TKey, TValue> where TKey : notnull
{
    private readonly record struct Entry(TKey Key, TValue Value, long Bytes);

    private readonly long _maxBytes;
    private readonly Func<TValue, long> _sizeSelector;
    private readonly Action<TValue>? _onEvicted;
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _map = new();
    private readonly LinkedList<Entry> _lru = new();
    private readonly object _gate = new();
    private long _currentBytes;

    public LruByteCache(
        long maxBytes,
        Func<TValue, long> sizeSelector,
        Action<TValue>? onEvicted = null)
    {
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        _maxBytes = maxBytes;
        _sizeSelector = sizeSelector;
        _onEvicted = onEvicted;
    }

    public long MaxBytes => _maxBytes;

    public long CurrentBytes
    {
        get
        {
            lock (_gate)
            {
                return _currentBytes;
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _map.Count;
            }
        }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }

        value = default!;
        return false;
    }

    public void Set(TKey key, TValue value)
    {
        var itemBytes = Math.Max(0, _sizeSelector(value));
        List<TValue>? evicted = null;

        lock (_gate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _currentBytes -= existing.Value.Bytes;
                _lru.Remove(existing);
                _map.Remove(key);

                if (_onEvicted is not null && !ReferenceEquals(existing.Value.Value, value))
                {
                    evicted ??= [];
                    evicted.Add(existing.Value.Value);
                }
            }

            if (itemBytes > _maxBytes)
            {
                if (_onEvicted is not null)
                {
                    evicted ??= [];
                    evicted.Add(value);
                }
            }
            else
            {
                var node = new LinkedListNode<Entry>(new Entry(key, value, itemBytes));
                _lru.AddFirst(node);
                _map[key] = node;
                _currentBytes += itemBytes;

                while (_currentBytes > _maxBytes && _lru.Last is { } tail)
                {
                    _lru.RemoveLast();
                    _map.Remove(tail.Value.Key);
                    _currentBytes -= tail.Value.Bytes;

                    if (_onEvicted is not null)
                    {
                        evicted ??= [];
                        evicted.Add(tail.Value.Value);
                    }
                }
            }
        }

        if (evicted is not null && _onEvicted is not null)
        {
            foreach (var item in evicted)
            {
                _onEvicted(item);
            }
        }
    }

    public void Clear()
    {
        List<TValue>? evicted = null;

        lock (_gate)
        {
            if (_onEvicted is not null && _lru.Count > 0)
            {
                evicted = new List<TValue>(_lru.Count);
                foreach (var entry in _lru)
                {
                    evicted.Add(entry.Value);
                }
            }

            _lru.Clear();
            _map.Clear();
            _currentBytes = 0;
        }

        if (evicted is not null && _onEvicted is not null)
        {
            foreach (var item in evicted)
            {
                _onEvicted(item);
            }
        }
    }
}
