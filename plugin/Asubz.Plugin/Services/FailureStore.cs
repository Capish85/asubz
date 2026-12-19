using System.Text.Json;

namespace Asubz.Plugin.Services;

/// <summary>Remembers items that keep failing so every run doesn't burn GPU time on the same broken file.
/// An entry is ignored again as soon as the media file changes (size or modification time).</summary>
public sealed class FailureStore
{
    public const int MaxAttempts = 3;

    public sealed class Entry
    {
        public long Size { get; set; }
        public long MTimeTicks { get; set; }
        public int Attempts { get; set; }
        public string LastError { get; set; } = "";
        public DateTime LastAttemptUtc { get; set; }
    }

    private readonly string _file;
    private readonly object _lock = new();
    private Dictionary<string, Entry> _entries;

    public FailureStore(string folder)
    {
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "failures.json");
        _entries = Load();
    }

    private Dictionary<string, Entry> Load()
    {
        try
        {
            if (File.Exists(_file))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_file));
                if (d is not null) return new Dictionary<string, Entry>(d, PathCompare.Comparer);
            }
        }
        catch (Exception) { /* corrupt file: start over rather than block the plugin */ }
        return new(PathCompare.Comparer);
    }

    private void Save()
    {
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, _file, overwrite: true);
    }

    private static (long Size, long MTime) Stamp(string mediaPath) => PathCompare.Stamp(mediaPath);

    /// <summary>True when the item failed MaxAttempts times and the file hasn't changed since.</summary>
    public bool ShouldSkip(string mediaPath)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(mediaPath, out var e)) return false;
            var (size, mtime) = Stamp(mediaPath);
            if (e.Size != size || e.MTimeTicks != mtime) { _entries.Remove(mediaPath); Save(); return false; }
            return e.Attempts >= MaxAttempts;
        }
    }

    public void RecordFailure(string mediaPath, string error)
    {
        lock (_lock)
        {
            var (size, mtime) = Stamp(mediaPath);
            if (!_entries.TryGetValue(mediaPath, out var e) || e.Size != size || e.MTimeTicks != mtime)
                e = _entries[mediaPath] = new Entry { Size = size, MTimeTicks = mtime };
            e.Attempts++;
            e.LastError = error.Length > 500 ? error[..500] : error;
            e.LastAttemptUtc = DateTime.UtcNow;
            Save();
        }
    }

    /// <summary>The item cannot be done as it is (e.g. not English for the built-in engine, no speech): skip it until the
    /// file changes or someone clears it, without spending further attempts.</summary>
    public void RecordPermanent(string mediaPath, string reason)
    {
        lock (_lock)
        {
            var (size, mtime) = Stamp(mediaPath);
            _entries[mediaPath] = new Entry { Size = size, MTimeTicks = mtime, Attempts = MaxAttempts, LastError = reason, LastAttemptUtc = DateTime.UtcNow };
            Save();
        }
    }

    public void RecordSuccess(string mediaPath)
    {
        lock (_lock) { if (_entries.Remove(mediaPath)) Save(); }
    }

    /// <summary>Forget one item (or all when path is null) so it is retried.</summary>
    public int Clear(string? mediaPath = null)
    {
        lock (_lock)
        {
            int n;
            if (mediaPath is null) { n = _entries.Count; _entries.Clear(); }
            else n = _entries.Remove(mediaPath) ? 1 : 0;
            if (n > 0) Save();
            return n;
        }
    }

    public IReadOnlyDictionary<string, Entry> Snapshot() { lock (_lock) return new Dictionary<string, Entry>(_entries, PathCompare.Comparer); }
}
