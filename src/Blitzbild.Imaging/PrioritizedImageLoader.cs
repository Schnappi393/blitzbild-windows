namespace Blitzbild.Imaging;

public enum ImageLoadPriority
{
    DetailImmediate = 0,
    DetailPreload = 1,
    GridVisible = 2,
    Background = 3
}

public sealed class PrioritizedImageLoader : IDisposable
{
    private sealed class PendingJob
    {
        public PendingJob(ImageCacheKey key, ImageLoadPriority priority, long sequence)
        {
            Key = key;
            Priority = priority;
            Sequence = sequence;
        }

        public ImageCacheKey Key { get; }
        public ImageLoadPriority Priority { get; set; }
        public long Sequence { get; set; }
        public TaskCompletionSource<DecodedImage?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ActiveWaiters;
        public bool IsPreload;
        public long PreloadGeneration;
        public bool IsDispatched;
        public bool IsFinished;
        public CancellationTokenSource WorkCts { get; } = new();
    }

    private readonly IImageDecoder _decoder;
    private readonly DiskThumbnailCache? _diskCache;
    private readonly LruByteCache<ImageCacheKey, DecodedImage> _decodedCache;
    private readonly PriorityQueue<PendingJob, (int Priority, long Sequence)> _queue = new();
    private readonly Dictionary<ImageCacheKey, PendingJob> _jobs = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Task[] _workers;
    private long _sequence;
    private long _preloadGeneration;
    private bool _disposed;

    public PrioritizedImageLoader(
        IImageDecoder decoder,
        long decodedCacheMaxBytes = 192L * 1024 * 1024,
        int? workerCount = null,
        DiskThumbnailCache? diskCache = null)
    {
        _decoder = decoder;
        _diskCache = diskCache;
        _decodedCache = new LruByteCache<ImageCacheKey, DecodedImage>(
            decodedCacheMaxBytes,
            img => img.ByteSize);

        var count = workerCount ?? Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
        _workers = new Task[count];
        for (var i = 0; i < count; i++)
        {
            _workers[i] = Task.Run(WorkerLoopAsync);
        }
    }

    public bool TryGetDecoded(ImageCacheKey key, out DecodedImage image) =>
        _decodedCache.TryGet(key, out image);

    public void CancelPreloads()
    {
        lock (_gate)
        {
            Interlocked.Increment(ref _preloadGeneration);
        }
    }

    public void ClearCache()
    {
        CancelPreloads();
        _decodedCache.Clear();
    }

    public void Preload(ImageCacheKey key, ImageLoadPriority priority = ImageLoadPriority.DetailPreload)
    {
        if (_disposed || _decodedCache.TryGet(key, out _))
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed || _decodedCache.TryGet(key, out _))
            {
                return;
            }

            if (_jobs.TryGetValue(key, out var existing))
            {
                if (priority < existing.Priority)
                {
                    existing.Priority = priority;
                    existing.Sequence = Interlocked.Increment(ref _sequence);
                    if (!existing.IsDispatched)
                    {
                        _queue.Enqueue(existing, ((int)existing.Priority, existing.Sequence));
                        _signal.Release();
                    }
                }

                existing.PreloadGeneration = Volatile.Read(ref _preloadGeneration);
                return;
            }

            var job = new PendingJob(key, priority, Interlocked.Increment(ref _sequence))
            {
                IsPreload = true,
                PreloadGeneration = Volatile.Read(ref _preloadGeneration)
            };
            _jobs[key] = job;
            _queue.Enqueue(job, ((int)job.Priority, job.Sequence));
            _signal.Release();
        }
    }

    public async Task<DecodedImage?> LoadAsync(
        ImageCacheKey key,
        ImageLoadPriority priority,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();

        if (_decodedCache.TryGet(key, out var cached))
        {
            return cached;
        }

        PendingJob job;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_decodedCache.TryGet(key, out cached))
            {
                return cached;
            }

            if (!_jobs.TryGetValue(key, out job!))
            {
                job = new PendingJob(key, priority, Interlocked.Increment(ref _sequence));
                _jobs[key] = job;
                _queue.Enqueue(job, ((int)job.Priority, job.Sequence));
                _signal.Release();
            }
            else if (priority < job.Priority)
            {
                job.Priority = priority;
                job.Sequence = Interlocked.Increment(ref _sequence);
                if (!job.IsDispatched)
                {
                    _queue.Enqueue(job, ((int)job.Priority, job.Sequence));
                    _signal.Release();
                }
            }

            job.IsPreload = false;
            job.ActiveWaiters++;
        }

        var waiterReleased = 0;
        void ReleaseOnce()
        {
            if (Interlocked.Exchange(ref waiterReleased, 1) == 0)
            {
                ReleaseWaiter(job);
            }
        }

        using var reg = ct.Register(ReleaseOnce);
        try
        {
            return await job.Completion.Task.WaitAsync(ct);
        }
        finally
        {
            ReleaseOnce();
        }
    }

    private void ReleaseWaiter(PendingJob job)
    {
        lock (_gate)
        {
            if (job.ActiveWaiters > 0)
            {
                job.ActiveWaiters--;
            }

            if (job.ActiveWaiters == 0 && !job.IsPreload && !job.IsFinished)
            {
                job.WorkCts.Cancel();
            }
        }
    }

    private async Task WorkerLoopAsync()
    {
        while (!_disposeCts.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(_disposeCts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            PendingJob? job = null;
            lock (_gate)
            {
                while (_queue.TryDequeue(out var candidate, out var queuedPriority))
                {
                    if (!_jobs.TryGetValue(candidate.Key, out var current) || !ReferenceEquals(current, candidate))
                    {
                        continue;
                    }

                    if (candidate.IsDispatched || candidate.Completion.Task.IsCompleted)
                    {
                        continue;
                    }

                    // Skip stale priority entry if a higher-priority re-enqueue exists.
                    if (queuedPriority.Priority != (int)candidate.Priority || queuedPriority.Sequence != candidate.Sequence)
                    {
                        continue;
                    }

                    if (candidate.ActiveWaiters == 0 &&
                        (!candidate.IsPreload || candidate.PreloadGeneration != Volatile.Read(ref _preloadGeneration)))
                    {
                        _jobs.Remove(candidate.Key);
                        candidate.IsFinished = true;
                        candidate.WorkCts.Dispose();
                        candidate.Completion.TrySetResult(null);
                        continue;
                    }

                    candidate.IsDispatched = true;
                    job = candidate;
                    break;
                }
            }

            if (job is null)
            {
                continue;
            }

            DecodedImage? decoded = null;
            try
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                    _disposeCts.Token,
                    job.WorkCts.Token);

                decoded = _diskCache?.TryLoad(job.Key, linkedCts.Token);
                if (decoded is null)
                {
                    decoded = _decoder.Decode(job.Key.FilePath, job.Key.MaxPixels, linkedCts.Token);
                    if (decoded is not null)
                    {
                        _diskCache?.Save(job.Key, decoded);
                    }
                }

                if (decoded is not null)
                {
                    _decodedCache.Set(job.Key, decoded);
                }
            }
            catch (OperationCanceledException)
            {
                decoded = null;
            }
            catch
            {
                decoded = null;
            }
            finally
            {
                lock (_gate)
                {
                    job.IsFinished = true;
                    _jobs.Remove(job.Key);
                }

                job.WorkCts.Dispose();
                job.Completion.TrySetResult(decoded);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _disposeCts.Cancel();
        lock (_gate)
        {
            foreach (var job in _jobs.Values)
            {
                job.WorkCts.Cancel();
                job.Completion.TrySetResult(null);
            }

            _jobs.Clear();
        }

        try
        {
            Task.WaitAll(_workers, TimeSpan.FromMilliseconds(500));
        }
        catch
        {
            // Ignore shutdown wait timeout.
        }

        _signal.Dispose();
        _disposeCts.Dispose();
        _decodedCache.Clear();
    }
}
