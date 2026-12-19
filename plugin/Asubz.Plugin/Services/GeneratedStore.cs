using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Asubz.Plugin.Services;

/// <summary>Paths compare case-insensitively only where the file system does (Windows, macOS).</summary>
public static class PathCompare
{
    public static StringComparer Comparer { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static (long Size, long MTime) Stamp(string path)
    {
        var fi = new FileInfo(path);
        return fi.Exists ? (fi.Length, fi.LastWriteTimeUtc.Ticks) : (-1, -1);
    }
}

/// <summary>Remembers every subtitle file Asubz wrote: for which media file (size + modification time at the time) and
/// what it contained. That tells our files apart from anyone else's and lets the plugin
/// <list type="bullet">
/// <item>replace its subtitle when the video is replaced by a different release (Radarr/Sonarr upgrades in place),</item>
/// <item>leave a language alone after the user deleted its subtitle (no regenerating what was removed on purpose),</item>
/// <item>remove its subtitles when their video is gone.</item>
/// </list>
/// A file someone edited after we wrote it is never touched.</summary>
public sealed class GeneratedStore
{
    public sealed class Entry
    {
        public string Media { get; set; } = "";
        public string Lang { get; set; } = "";
        public long MediaSize { get; set; }
        public long MediaMTimeTicks { get; set; }
        public string Sha256 { get; set; } = "";
        public DateTime WrittenUtc { get; set; }
    }

    public enum State
    {
        /// <summary>Not ours.</summary>
        Unknown,
        /// <summary>Ours, present, made for the current video.</summary>
        Current,
        /// <summary>Ours, unchanged, but the video changed since: replace it.</summary>
        Stale,
        /// <summary>Ours and the user deleted it while the video stayed the same: don't regenerate.</summary>
        Deleted,
        /// <summary>Ours, but edited by someone since: keep it, never overwrite.</summary>
        Edited,
    }

    private readonly string _file;
    private readonly object _lock = new();
    private Dictionary<string, Entry> _entries;   // key: subtitle path

    public GeneratedStore(string folder)
    {
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "generated.json");
        _entries = Load();
    }

    private Dictionary<string, Entry> Load()
    {
        try
        {
            if (File.Exists(_file) && JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_file)) is { } d)
                return new Dictionary<string, Entry>(d, PathCompare.Comparer);
        }
        catch (Exception) { /* corrupt: start over; worst case an old file of ours counts as someone else's */ }
        return new(PathCompare.Comparer);
    }

    private void Save()
    {
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, _file, overwrite: true);
    }

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string HashFile(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    public void Record(string subtitlePath, string mediaPath, string lang, string text)
    {
        var (size, mtime) = PathCompare.Stamp(mediaPath);
        lock (_lock)
        {
            _entries[subtitlePath] = new Entry
            {
                Media = mediaPath, Lang = lang, MediaSize = size, MediaMTimeTicks = mtime, Sha256 = Hash(text), WrittenUtc = DateTime.UtcNow,
            };
            Save();
        }
    }

    public bool IsOurs(string subtitlePath) { lock (_lock) return _entries.ContainsKey(subtitlePath); }

    public State Check(string subtitlePath)
    {
        Entry? e;
        lock (_lock) { if (!_entries.TryGetValue(subtitlePath, out e)) return State.Unknown; }
        var (size, mtime) = PathCompare.Stamp(e.Media);
        var sameVideo = size == e.MediaSize && mtime == e.MediaMTimeTicks;
        if (!File.Exists(subtitlePath)) return sameVideo ? State.Deleted : State.Stale;
        string hash;
        try { hash = HashFile(subtitlePath); } catch (IOException) { return State.Edited; }
        if (hash != e.Sha256) return State.Edited;
        return sameVideo ? State.Current : State.Stale;
    }

    /// <summary>Removes our unchanged subtitle file (replaced video) and forgets it. False when it isn't ours or was edited.</summary>
    public bool RemoveStale(string subtitlePath)
    {
        if (Check(subtitlePath) != State.Stale) return false;
        try { if (File.Exists(subtitlePath)) File.Delete(subtitlePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        Forget(subtitlePath);
        return true;
    }

    public void Forget(string subtitlePath) { lock (_lock) { if (_entries.Remove(subtitlePath)) Save(); } }

    /// <summary>Lets deleted subtitles be generated again (all, or those of one video).</summary>
    public int ForgetDeleted(string? mediaPath = null)
    {
        var gone = Snapshot().Where(kv => (mediaPath is null || PathCompare.Comparer.Equals(kv.Value.Media, mediaPath))
                                          && Check(kv.Key) == State.Deleted).Select(kv => kv.Key).ToList();
        foreach (var k in gone) Forget(k);
        return gone.Count;
    }

    /// <summary>Deletes our unchanged subtitles whose video no longer exists. Returns how many were removed.</summary>
    public int CleanOrphans()
    {
        var n = 0;
        foreach (var (sub, e) in Snapshot())
        {
            if (File.Exists(e.Media)) continue;
            if (File.Exists(sub))
            {
                try { if (HashFile(sub) != e.Sha256) { Forget(sub); continue; } File.Delete(sub); n++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            }
            Forget(sub);
        }
        return n;
    }

    public IReadOnlyDictionary<string, Entry> Snapshot() { lock (_lock) return new Dictionary<string, Entry>(_entries, PathCompare.Comparer); }
}
