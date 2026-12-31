namespace Asubz.Plugin.Services;

/// <summary>How sure the speech model was, per video, for the plugin page's "check these first" list. The share of words
/// heard with under 0.6 confidence follows real accuracy (run 111, nine clips × two models: correlation -0.78 with the
/// share of official-subtitle words found; Landman 2 %, 94-96 % found; Slow Horses' chase 10-13 %, 69-80 %).</summary>
public sealed class QualityStore
{
    public const int MaxEntries = 2000;
    public const double Unsure = 0.6;

    public sealed class Entry
    {
        public string Name { get; set; } = "";
        /// <summary>"transcribed", "subtitles" (the video's own English subtitles were translated) or "burned-in".</summary>
        public string Source { get; set; } = "";
        public string? Model { get; set; }
        public int Words { get; set; }
        /// <summary>Share of words heard with under <see cref="Unsure"/> confidence (null when not transcribed).</summary>
        public double? UnsureShare { get; set; }
        public int BurnedLines { get; set; }
        public DateTime WhenUtc { get; set; }
        /// <summary>When its video was found gone (kept in quality-gone.json for a move, run 287); null otherwise.</summary>
        public DateTime? GoneUtc { get; set; }
    }

    /// <summary>"good" under 4 % unsure words, "fair" under 8 %, else "check".</summary>
    public static string Label(double? unsure) => unsure switch { null => "", < 0.04 => "good", < 0.08 => "fair", _ => "check" };

    public static double? UnsureShareOf(IReadOnlyCollection<Local.Word> words) =>
        words.Count == 0 ? null : words.Count(w => w.Prob < Unsure) / (double)words.Count;

    private readonly string _file;
    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries;

    /// <summary>Lines of videos found gone, for a move recognised later (<see cref="Moved"/>), also after a restart:
    /// saved (run 287), as the moved subtitles are (run 286), and dropped after <see cref="GeneratedStore.MovedFor"/>.</summary>
    private readonly Dictionary<string, Entry> _forgotten;
    private readonly string _goneFile;

    public QualityStore(string folder)
    {
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "quality.json");
        _entries = StoreFile.Load<Entry>(_file);
        _goneFile = Path.Combine(folder, "quality-gone.json");
        _forgotten = StoreFile.Load<Entry>(_goneFile);
    }

    public void Set(string mediaPath, Entry e)
    {
        lock (_lock)
        {
            _entries[mediaPath] = e;
            if (_entries.Count > MaxEntries)
                foreach (var old in _entries.OrderBy(kv => kv.Value.WhenUtc).Take(_entries.Count - MaxEntries).Select(kv => kv.Key).ToList())
                    _entries.Remove(old);
            StoreFile.TrySave(_file, _entries);
        }
    }

    /// <summary>Drops the entries of videos that are gone (not those on a share that is only offline). Run 210: deleted
    /// videos stayed on the page's "check these first" list, the least sure first, until 2000 newer ones pushed them out.</summary>
    public int ForgetGone(DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        lock (_lock)
        {
            var gone = _entries.Keys.Where(PathCompare.IsGone).ToList();
            foreach (var k in gone) { var e = _entries[k]; e.GoneUtc = now; _forgotten[k] = e; _entries.Remove(k); }
            var old = _forgotten.Where(kv => now - (kv.Value.GoneUtc ?? now) > GeneratedStore.MovedFor).Select(kv => kv.Key).ToList();
            foreach (var k in old) _forgotten.Remove(k);
            if (gone.Count > 0) StoreFile.TrySave(_file, _entries);
            if (gone.Count > 0 || old.Count > 0) StoreFile.TrySave(_goneFile, _forgotten);
            return gone.Count;
        }
    }

    /// <summary>The line of a video that moved (its subtitles were found again in the new folder): under the new path.
    /// The old line was dropped by <see cref="ForgetGone"/> at the start of the run, so it is kept here for the session.</summary>
    public bool Moved(string oldMediaPath, string newMediaPath)
    {
        lock (_lock)
        {
            if (_entries.ContainsKey(newMediaPath)) return false;
            var wasGone = false;
            if (!_entries.Remove(oldMediaPath, out var e)) wasGone = _forgotten.Remove(oldMediaPath, out e);
            if (e is not null)
            {
                e.GoneUtc = null;
                _entries[newMediaPath] = e;
                StoreFile.TrySave(_file, _entries);
                if (wasGone) StoreFile.TrySave(_goneFile, _forgotten);
                return true;
            }
            return false;
        }
    }

    public Dictionary<string, Entry> Snapshot()
    {
        lock (_lock) return new Dictionary<string, Entry>(_entries, PathCompare.Comparer);
    }
}
