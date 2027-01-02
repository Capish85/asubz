using MediaBrowser.Controller.Library;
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

    /// <summary>True only when a missing media file is really gone: its folder is still there (file deleted), or its folder
    /// is gone while the folder above is there (folder deleted). Anything else looks like an unreachable share (NAS
    /// offline, unmounted drive) and must not count as deleted.</summary>
    public static bool IsGone(string mediaPath)
    {
        if (File.Exists(mediaPath)) return false;
        var dir = Path.GetDirectoryName(mediaPath);
        if (string.IsNullOrEmpty(dir)) return false;
        // an unmounted mount point is an empty folder: an empty folder proves nothing
        static bool NonEmpty(string d) { try { return Directory.Exists(d) && Directory.EnumerateFileSystemEntries(d).Any(); } catch (Exception) { return false; } }
        if (Directory.Exists(dir)) return NonEmpty(dir);
        var parent = Path.GetDirectoryName(dir);
        return !string.IsNullOrEmpty(parent) && NonEmpty(parent);
    }
}

/// <summary>Load/save of the plugin's small JSON state files.</summary>
internal static class StoreFile
{
    /// <summary>The saved entries; when the file is damaged or missing, the copy kept by the save before (run 189: losing
    /// the list of generated files made Asubz take its own subtitles for the user's, never replaced after an upgrade).</summary>
    public static Dictionary<string, T> Load<T>(string file)
    {
        if (TryLoad<T>(file, keepBad: true) is { } d) return d;
        return TryLoad<T>(file + ".bak", keepBad: false) ?? new(PathCompare.Comparer);
    }

    private static Dictionary<string, T>? TryLoad<T>(string file, bool keepBad)
    {
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<Dictionary<string, T>>(File.ReadAllText(file)) is { } d)
                // an entry of null (a hand edit, a damaged write) took the plugin down at the first look at it (run 303)
                return new Dictionary<string, T>(d.Where(kv => kv.Value is not null), PathCompare.Comparer);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // keep the damaged file for inspection instead of overwriting it with the next save
            if (keepBad) try { File.Copy(file, file + ".bad", overwrite: true); } catch (Exception) { /* best effort */ }
        }
        return null;
    }

    /// <summary>Writes atomically: the new text is on the disk before it replaces the file (a power cut can't leave an
    /// empty one), and the file it replaces is kept as .bak. False when the data folder can't be written (disk full,
    /// permissions): the state stays in memory, and a finished subtitle must never fail because its bookkeeping could not
    /// be saved.</summary>
    public static bool TrySave<T>(string file, Dictionary<string, T> entries)
    {
        var tmp = file + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, entries, new JsonSerializerOptions { WriteIndented = true });
                fs.Flush(flushToDisk: true);
            }
            if (File.Exists(file)) try { File.Copy(file, file + ".bak", overwrite: true); } catch (IOException) { /* no backup this time */ }
            File.Move(tmp, file, overwrite: true);
            return true;
        }
        // not only the disk: a value JSON can't hold (NaN, infinity) throws from the serializer, which went up through
        // the video that had just been made (run 350)
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException)
        {
            try { File.Delete(tmp); } catch (Exception) { /* best effort */ }
            return false;
        }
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
        /// <summary>The Asubz version that wrote it (null: before 0.5.24, which started recording it), so a later fix can
        /// tell which files it would change.</summary>
        public string? Version { get; set; }
        /// <summary>The subtitle file's size and modification time when its content was last confirmed as ours (0: not
        /// yet, entries from before run 147). While they are unchanged, listing the library needn't read the file again.</summary>
        public long SubSize { get; set; }
        public long SubMTimeTicks { get; set; }
        /// <summary>When its video and subtitle were both found gone (kept in moved.json, run 286); null otherwise.</summary>
        public DateTime? MovedUtc { get; set; }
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
        _movedFile = Path.Combine(folder, "moved.json");
        _moved = StoreFile.Load<Entry>(_movedFile);
        _entries = StoreFile.Load<Entry>(_file);   // damaged: kept as .bad, the previous save (.bak) used, else start over (old files of ours count as someone else's)
    }

    private bool _learned;
    /// <summary>Entries whose video and subtitle were both gone at a <see cref="CleanOrphans"/>: most often a folder
    /// moved or renamed, with the subtitles inside it (run 254), so <see cref="Adopt"/> can find them; key: the old
    /// subtitle path. Saved (run 286): kept only for the session, a move the library hadn't scanned yet when the run
    /// started, or a run stopped before the moved video, lost them for good. Dropped after <see cref="MovedFor"/>.</summary>
    private readonly Dictionary<string, Entry> _moved;
    private readonly string _movedFile;
    public static readonly TimeSpan MovedFor = TimeSpan.FromDays(30);

    /// <summary>A moved subtitle taken back by <see cref="Adopt"/>: the video's old path and its new one (run 285: for the
    /// quality list, whose line for the video was otherwise lost with the move).</summary>
    public Action<string, string>? Adopted { get; set; }

    private void Save() { if (StoreFile.TrySave(_file, _entries)) _learned = false; }

    /// <summary>Saves subtitle stamps confirmed while listing (run 148): on a complete library nothing else changes the
    /// store, and without this every restart would read all files again on the first run.</summary>
    public void SaveLearned() { lock (_lock) if (_learned) Save(); }

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string HashFile(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    public void Record(string subtitlePath, string mediaPath, string lang, string text)
    {
        var (size, mtime) = PathCompare.Stamp(mediaPath);
        var hash = Hash(text);
        // the file was written before this is called: its stamp counts only if it holds exactly this text
        var (subSize, subTime) = PathCompare.Stamp(subtitlePath);
        try { if (subSize >= 0 && HashFile(subtitlePath) != hash) subSize = subTime = 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { subSize = subTime = 0; }
        lock (_lock)
        {
            _entries[subtitlePath] = new Entry
            {
                Media = mediaPath, Lang = lang, MediaSize = size, MediaMTimeTicks = mtime, Sha256 = hash, WrittenUtc = DateTime.UtcNow,
                Version = typeof(GeneratedStore).Assembly.GetName().Version?.ToString(),
                SubSize = Math.Max(0, subSize), SubMTimeTicks = Math.Max(0, subTime),
            };
            Save();
        }
    }

    public bool IsOurs(string subtitlePath) { lock (_lock) return _entries.ContainsKey(subtitlePath); }

    /// <param name="verify">Read the file and compare its content even when its size and modification time are as last
    /// confirmed: always before deleting or replacing it. Without it (listing the library) an unchanged stamp is enough
    /// (run 147: the scheduled task read all 1,275 of a library's subtitles over the network on every run).</param>
    public State Check(string subtitlePath, bool verify = false)
    {
        Entry? e;
        lock (_lock) { if (!_entries.TryGetValue(subtitlePath, out e)) return State.Unknown; }
        var (size, mtime) = PathCompare.Stamp(e.Media);
        var sameVideo = size == e.MediaSize && mtime == e.MediaMTimeTicks;
        var (subSize, subTime) = PathCompare.Stamp(subtitlePath);
        if (subSize < 0) return sameVideo ? State.Deleted : State.Stale;
        bool known;
        lock (_lock) known = e.SubSize > 0 && e.SubSize == subSize && e.SubMTimeTicks == subTime;
        if (!known || verify)
        {
            string hash;
            // unreadable (locked, or permissions changed): treat as the user's, never as ours to replace (run 74: an
            // UnauthorizedAccessException here escaped and stopped the whole task while it listed the videos)
            try { hash = HashFile(subtitlePath); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return State.Edited; }
            if (hash != e.Sha256) return State.Edited;
            lock (_lock)
            {
                if (e.SubSize != subSize || e.SubMTimeTicks != subTime) _learned = true;
                e.SubSize = subSize; e.SubMTimeTicks = subTime;   // saved with the next change, or by SaveLearned
            }
        }
        return sameVideo ? State.Current : State.Stale;
    }

    /// <summary>Removes our unchanged subtitle file (replaced video) and forgets it. False when it isn't ours or was edited.</summary>
    public bool RemoveStale(string subtitlePath)
    {
        if (Check(subtitlePath, verify: true) != State.Stale) return false;
        try { if (File.Exists(subtitlePath)) Delete(subtitlePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        Forget(subtitlePath);
        return true;
    }

    /// <summary>Deletes our subtitle (only when it is ours, unchanged and made for the current video) and forgets it, so
    /// it is made again: a file we delete ourselves must not count as one the user deleted.</summary>
    public bool RemoveForRemake(string subtitlePath)
    {
        if (Check(subtitlePath, verify: true) != State.Current) return false;
        try { Delete(subtitlePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        Forget(subtitlePath);
        return true;
    }

    public void Forget(string subtitlePath) { lock (_lock) { if (_entries.Remove(subtitlePath)) Save(); } }

    /// <summary>Lets deleted subtitles be generated again (all, those of one video, or one language of it).</summary>
    public int ForgetDeleted(string? mediaPath = null, string? lang = null)
    {
        var gone = Snapshot().Where(kv => (mediaPath is null || PathCompare.Comparer.Equals(kv.Value.Media, mediaPath))
                                          && (lang is null || (SubtitleNaming.Normalize(kv.Value.Lang) ?? kv.Value.Lang) == lang)
                                          && Check(kv.Key) == State.Deleted).Select(kv => kv.Key).ToList();
        foreach (var k in gone) Forget(k);
        return gone.Count;
    }

    /// <summary>Deletes our unchanged subtitles whose video no longer exists. Returns how many were removed.
    /// Videos on an unreachable share are left alone (see <see cref="PathCompare.IsGone"/>).</summary>
    public int CleanOrphans(DateTime? nowUtc = null)
    {
        var n = 0;
        var now = nowUtc ?? DateTime.UtcNow;
        lock (_lock)
            foreach (var k in _moved.Where(kv => now - (kv.Value.MovedUtc ?? now) > MovedFor).Select(kv => kv.Key).ToList())
                _moved.Remove(k);
        foreach (var (sub, e) in Snapshot())
        {
            if (!PathCompare.IsGone(e.Media)) continue;
            if (File.Exists(sub))
            {
                try { if (HashFile(sub) != e.Sha256) { Forget(sub); continue; } Delete(sub); n++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            }
            else lock (_lock) { e.MovedUtc ??= now; _moved[sub] = e; }
            Forget(sub);
        }
        lock (_lock) StoreFile.TrySave(_movedFile, _moved);
        return n;
    }

    /// <summary>Takes an unknown subtitle file back as ours when it is one of ours that moved: the same language, made for a
    /// video of the same size and modification time (a moved folder keeps both) and with exactly the text we wrote. Without
    /// this, after a folder was renamed our subtitles counted as the user's: never replaced when the video was upgraded,
    /// never removed with it, and "Make again" couldn't touch them (run 254).</summary>
    public bool Adopt(string subtitlePath, string mediaPath, string lang)
    {
        List<Entry> could;
        lock (_lock)
        {
            if (_moved.Count == 0 || _entries.ContainsKey(subtitlePath)) return false;
            could = _moved.Values.Where(m => m.Lang == lang).ToList();
        }
        if (could.Count == 0) return false;
        var (size, mtime) = PathCompare.Stamp(mediaPath);
        could = could.Where(m => size >= 0 && m.MediaSize == size && m.MediaMTimeTicks == mtime).ToList();
        if (could.Count == 0) return false;
        string hash;
        try { hash = HashFile(subtitlePath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        var was = could.FirstOrDefault(m => m.Sha256 == hash);
        if (was is null) return false;
        var (subSize, subTime) = PathCompare.Stamp(subtitlePath);
        lock (_lock)
        {
            var key = _moved.FirstOrDefault(kv => ReferenceEquals(kv.Value, was)).Key;
            if (key is null || _entries.ContainsKey(subtitlePath) || !_moved.Remove(key)) return false;
            StoreFile.TrySave(_movedFile, _moved);
            _entries[subtitlePath] = new Entry
            {
                Media = mediaPath, Lang = was.Lang, MediaSize = was.MediaSize, MediaMTimeTicks = was.MediaMTimeTicks, Sha256 = was.Sha256,
                WrittenUtc = was.WrittenUtc, Version = was.Version, SubSize = Math.Max(0, subSize), SubMTimeTicks = Math.Max(0, subTime),
            };
            Save();
        }
        if (!PathCompare.Comparer.Equals(was.Media, mediaPath)) Adopted?.Invoke(was.Media, mediaPath);
        return true;
    }

    /// <summary>Removes our unchanged subtitles of every video whose English one (ours, unchanged) <paramref name="foreign"/>
    /// says is gibberish, with their Swedish/Spanish translations of it. Returns those videos. For subtitles made before
    /// the language check existed (run 46: 0.5.4 wrote One Piece/Naruto files with mislabelled or untagged audio).</summary>
    public List<string> RemoveForeign(Func<string, bool> foreign)
    {
        var videos = new List<string>();
        foreach (var (sub, e) in Snapshot())
        {
            if (e.Lang != "en" || Check(sub, verify: true) != State.Current) continue;
            string text;
            try { text = File.ReadAllText(sub); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (!foreign(text)) continue;
            foreach (var (other, oe) in Snapshot())
            {
                if (!PathCompare.Comparer.Equals(oe.Media, e.Media) || Check(other, verify: true) != State.Current) continue;
                try { Delete(other); Forget(other); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            videos.Add(e.Media);
        }
        return videos;
    }

    /// <summary>Jellyfin's folder watcher, told about each subtitle deleted here so it doesn't re-scan the whole library
    /// (run 36). Null in tests and outside Jellyfin.</summary>
    public ILibraryMonitor? Monitor { get; init; }

    private void Delete(string path)
    {
        Monitor?.ReportFileSystemChangeBeginning(path);
        try { File.Delete(path); }
        finally { QuietPaths.Done(Monitor, path); }
    }

    public IReadOnlyDictionary<string, Entry> Snapshot() { lock (_lock) return new Dictionary<string, Entry>(_entries, PathCompare.Comparer); }
}
