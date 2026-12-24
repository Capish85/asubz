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
    }

    /// <summary>"good" under 4 % unsure words, "fair" under 8 %, else "check".</summary>
    public static string Label(double? unsure) => unsure switch { null => "", < 0.04 => "good", < 0.08 => "fair", _ => "check" };

    public static double? UnsureShareOf(IReadOnlyCollection<Local.Word> words) =>
        words.Count == 0 ? null : words.Count(w => w.Prob < Unsure) / (double)words.Count;

    private readonly string _file;
    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries;

    public QualityStore(string folder)
    {
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "quality.json");
        _entries = StoreFile.Load<Entry>(_file);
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

    public Dictionary<string, Entry> Snapshot()
    {
        lock (_lock) return new Dictionary<string, Entry>(_entries, PathCompare.Comparer);
    }
}
