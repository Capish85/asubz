namespace Asubz.Plugin.Local;

/// <summary>Keeps the loaded speech and translation models between videos of a batch, instead of loading 650 MB and
/// optimising the graph again for every episode, and releases them (and their memory) once nothing has used them for
/// <see cref="Idle"/>. One entry per kind: a new key (other model folder, other thread count) replaces the old one.</summary>
public sealed class ModelCache : IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (string Key, IDisposable Value)> _items = new();
    private readonly Timer _timer;
    private int _users;
    private bool _disposed;

    public ModelCache(TimeSpan idle)
    {
        Idle = idle;
        _timer = new Timer(_ => Expire(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public TimeSpan Idle { get; }

    /// <summary>Number of loaded models (for tests and the log).</summary>
    public int Count { get { lock (_lock) return _items.Count; } }

    /// <summary>The key of the loaded model of this kind, or null.</summary>
    public string? KeyOf(string kind) { lock (_lock) return _items.TryGetValue(kind, out var e) ? e.Key : null; }

    public bool Has(string kind, string key) { lock (_lock) return _items.TryGetValue(kind, out var e) && e.Key == key; }

    /// <summary>Releases the model of <paramref name="kind"/> unless it has <paramref name="key"/>: before measuring free
    /// memory for a different model, so the one it replaces isn't counted against it.</summary>
    public void DropOther(string kind, string key)
    {
        IDisposable? old = null;
        lock (_lock)
            if (_items.TryGetValue(kind, out var e) && e.Key != key) { old = e.Value; _items.Remove(kind); }
        old?.Dispose();
    }

    /// <summary>Releases the model of <paramref name="kind"/> now (one not worth keeping between videos).</summary>
    public void Drop(string kind)
    {
        IDisposable? old = null;
        lock (_lock)
            if (_items.Remove(kind, out var e)) old = e.Value;
        old?.Dispose();
    }

    /// <summary>Marks a batch step as using the cache: nothing is released until every user is done (+ <see cref="Idle"/>).</summary>
    public IDisposable Use()
    {
        lock (_lock) { _users++; _timer.Change(Timeout.Infinite, Timeout.Infinite); }
        return new Lease(this);
    }

    /// <summary>The cached model, or a new one from <paramref name="create"/> (outside the lock: loading takes seconds).</summary>
    public T Get<T>(string kind, string key, Func<T> create) where T : class, IDisposable
    {
        IDisposable? old = null;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_items.TryGetValue(kind, out var e))
            {
                if (e.Key == key) return (T)e.Value;
                old = e.Value; _items.Remove(kind);
            }
        }
        old?.Dispose();
        var made = create();
        lock (_lock)
        {
            if (_disposed) { made.Dispose(); throw new ObjectDisposedException(nameof(ModelCache)); }
            _items[kind] = (key, made);
        }
        return made;
    }

    private void Release()
    {
        lock (_lock)
            if (--_users == 0 && !_disposed) _timer.Change(Idle, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Releases every model now unless one is in use.</summary>
    public void Expire()
    {
        List<IDisposable> drop;
        lock (_lock)
        {
            if (_users > 0) return;
            drop = _items.Values.Select(v => v.Value).ToList();
            _items.Clear();
        }
        foreach (var d in drop) d.Dispose();
    }

    public void Dispose()
    {
        lock (_lock) { if (_disposed) return; _disposed = true; _users = 0; }
        _timer.Dispose();
        Expire();
    }

    private sealed class Lease : IDisposable
    {
        private ModelCache? _owner;
        public Lease(ModelCache owner) => _owner = owner;
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Release();
    }
}
