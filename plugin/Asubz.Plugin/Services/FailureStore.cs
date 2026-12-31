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

        /// <summary>The plugin version that recorded the last attempt (null: recorded before versions were kept).</summary>
        public string? Version { get; set; }

        /// <summary>A skip that a new version would decide the same way (no English speech, nothing to transcribe).</summary>
        public bool Permanent { get; set; }

        /// <summary>For a "not English" skip: the subtitle files beside the video then (<see cref="Sidecars"/>). English
        /// subtitles added later (Bazarr, a download) can be translated, so a change lifts the skip.</summary>
        public string? Sidecars { get; set; }

        /// <summary>When the video was first found gone (null: there at the last look); forgotten after <see cref="GoneFor"/>.</summary>
        public DateTime? GoneSinceUtc { get; set; }
    }

    /// <summary>How long the record of a deleted video is kept, in case it was only moved (run 256: they stayed on the
    /// page's list of failures for good).</summary>
    public static readonly TimeSpan GoneFor = TimeSpan.FromDays(30);

    private readonly string _version;

    private readonly string _file;
    private readonly object _lock = new();
    private Dictionary<string, Entry> _entries;

    /// <param name="version">The running plugin's version (default: this assembly's).</param>
    public FailureStore(string folder, string? version = null)
    {
        _version = version ?? typeof(FailureStore).Assembly.GetName().Version?.ToString() ?? "?";
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "failures.json");
        _entries = StoreFile.Load<Entry>(_file);   // damaged: kept as .bad, start over rather than block the plugin
        // up to 0.5.4 the audio track was mapped by Jellyfin's stream number, which is shifted when subtitle files sit
        // beside the video: those failures were Asubz's own, so the videos get a fresh start. Once: a damaged file
        // fails with the same ffmpeg message, and must not be retried after every restart.
        var marker = Path.Combine(folder, MigratedMarker);
        if (File.Exists(marker)) return;
        var wrongStream = _entries.Where(kv => WrongStreamError(kv.Value.LastError)).Select(kv => kv.Key).ToList();
        foreach (var k in wrongStream) _entries.Remove(k);
        if (wrongStream.Count > 0) Save();
        try { File.WriteAllText(marker, "wrong-stream failures from 0.5.4 and older cleared " + DateTime.UtcNow.ToString("o")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* tried again next start */ }
    }

    public const string MigratedMarker = "failures.stream-fix";

    private static bool WrongStreamError(string error) =>
        error.Contains("ffmpeg failed", StringComparison.Ordinal)
        && (error.Contains("matches no streams", StringComparison.Ordinal) || error.Contains("does not contain any stream", StringComparison.Ordinal));

    private void Save() => StoreFile.TrySave(_file, _entries);

    private static (long Size, long MTime) Stamp(string mediaPath) => PathCompare.Stamp(mediaPath);

    /// <summary>Reasons that only hold for the built-in engine (English only, and Parakeet turning other languages into
    /// English-sounding nonsense): the separate GPU engine transcribes those videos.</summary>
    public static bool BuiltInOnly(string error) =>
        error.Contains("the built-in engine only transcribes English", StringComparison.Ordinal)
        || error.Contains("the built-in engine doesn't transcribe this language", StringComparison.Ordinal)
        || error.Contains("doesn't sound like English", StringComparison.Ordinal)
        || error.Contains("read like another language spelled as English", StringComparison.Ordinal);

    /// <summary>True when the item failed MaxAttempts times and the file hasn't changed since.</summary>
    /// <param name="remoteEngine">The separate engine is in use: skips that only hold for the built-in engine don't apply.
    /// They are kept, so switching back skips them again (run 70: 135 videos were skipped as not English while the
    /// settings pointed at the GPU engine).</param>
    /// <param name="otherLanguages">"Transcribe other European languages" is on: a skip recorded while it was off ("only
    /// transcribes English") is looked at again (run 119); one it can't help is then recorded as "doesn't transcribe this
    /// language", which stays.</param>
    public bool ShouldSkip(string mediaPath, bool remoteEngine = false, bool otherLanguages = false)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(mediaPath, out var e) && !TakeMoved(mediaPath, out e)) return false;
            if (remoteEngine && BuiltInOnly(e.LastError)) return false;
            if (otherLanguages && e.LastError.Contains("the built-in engine only transcribes English", StringComparison.Ordinal)) return false;
            var (size, mtime) = Stamp(mediaPath);
            if (size < 0) return e.Attempts >= MaxAttempts;   // unreachable right now (NAS offline): keep the record
            if (e.Size != size || e.MTimeTicks != mtime) { _entries.Remove(mediaPath); Save(); return false; }
            if (e.Sidecars is not null && BuiltInOnly(e.LastError) && Sidecars(mediaPath) != e.Sidecars) { _entries.Remove(mediaPath); Save(); return false; }
            return e.Attempts >= MaxAttempts && !RetryAfterUpdate(e);
        }
    }

    /// <summary>A video that failed under an older plugin version gets one more attempt with this one: an update often
    /// fixes the cause (0.5.5's audio-track fix needed a one-off migration for this). Failing again records this version,
    /// so it is tried once per version, not every run.</summary>
    private bool RetryAfterUpdate(Entry e) =>
        ((!e.Permanent || WasPermanentIncomplete(e)) && e.Version is not null && e.Version != _version) || NewForLanguage(e);

    /// <summary>Set aside for good as incomplete by a version before run 270, which made that an ordinary failure (a read
    /// that broke off on a share looks the same): it gets the one try after an update that other failures get.</summary>
    private static bool WasPermanentIncomplete(Entry e) =>
        e.Permanent && (e.LastError.StartsWith("the file looks incomplete", StringComparison.Ordinal)
                        // skipped unread for its series (run 296), not on its own audio: heard once after an update; the
                        // series memory starts empty then, so three episodes a series are listened to, the rest skipped again
                        || e.LastError.StartsWith("untagged audio, and ", StringComparison.Ordinal));

    /// <summary>The first version that reads English subtitles burned into a video whose speech isn't English.</summary>
    public static readonly Version HardsubSince = new(0, 6, 0, 0);

    /// <summary>A video skipped as not English by a version before <see cref="HardsubSince"/> (or one that kept no version)
    /// gets one more look: it may have English subtitles burned in. Looked at again, it records this version.</summary>
    private bool NewForLanguage(Entry e) =>
        BuiltInOnly(e.LastError) && (e.Version is null || (Version.TryParse(e.Version, out var v) && v < HardsubSince))
        && Version.TryParse(_version, out var now) && now >= HardsubSince;

    private Dictionary<string, List<string>> _moved = new(PathCompare.Comparer);

    /// <summary>Notes the entries whose video is gone, by file name, so <see cref="ShouldSkip"/> finds them where the video
    /// moved to (run 255: after a folder was renamed, every video skipped in it as not English or without speech was
    /// transcribed whole again, only to be skipped again). Once per task run: it looks at each recorded video.</summary>
    public int NoteMoved(DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var gone = Snapshot().Keys.Where(PathCompare.IsGone).ToList();
        lock (_lock)
        {
            var changed = false;
            var isGone = gone.ToHashSet(PathCompare.Comparer);
            foreach (var (k, e) in _entries.ToList())
            {
                if (!isGone.Contains(k)) { if (e.GoneSinceUtc is not null) { e.GoneSinceUtc = null; changed = true; } continue; }
                if (e.GoneSinceUtc is null) { e.GoneSinceUtc = now; changed = true; }
                else if (now - e.GoneSinceUtc.Value > GoneFor) { _entries.Remove(k); changed = true; }
            }
            if (changed) Save();
            gone = gone.Where(_entries.ContainsKey).ToList();
        }
        var moved = new Dictionary<string, List<string>>(PathCompare.Comparer);
        foreach (var k in gone)
        {
            var name = Path.GetFileName(k);
            if (!moved.TryGetValue(name, out var l)) moved[name] = l = new();
            l.Add(k);
        }
        lock (_lock) _moved = moved;
        return gone.Count;
    }

    /// <summary>Under the lock: the entry of a gone video with this file name, size and modification time, moved to this path.</summary>
    private bool TakeMoved(string mediaPath, out Entry e)
    {
        e = null!;
        if (_moved.Count == 0 || !_moved.TryGetValue(Path.GetFileName(mediaPath), out var olds)) return false;
        var (size, mtime) = Stamp(mediaPath);
        if (size < 0) return false;
        foreach (var old in olds)
            if (_entries.TryGetValue(old, out var was) && was.Size == size && was.MTimeTicks == mtime)
            {
                olds.Remove(old);
                _entries.Remove(old);
                was.GoneSinceUtc = null;
                e = _entries[mediaPath] = was;
                Save();
                return true;
            }
        return false;
    }

    public void RecordFailure(string mediaPath, string error)
    {
        lock (_lock)
        {
            var (size, mtime) = Stamp(mediaPath);
            if (!_entries.TryGetValue(mediaPath, out var e) || e.Size != size || e.MTimeTicks != mtime)
                e = _entries[mediaPath] = new Entry { Size = size, MTimeTicks = mtime };
            e.Attempts++;
            e.Permanent = false;   // what failed now is an ordinary failure, whatever the record said before
            e.LastError = error.Length > 500 ? error[..500] : error;
            e.LastAttemptUtc = DateTime.UtcNow;
            e.Version = _version;
            Save();
        }
    }

    /// <summary>The item cannot be done as it is (e.g. not English for the built-in engine, no speech): skip it until the
    /// file changes or someone clears it, without spending further attempts.</summary>
    /// <param name="listed">The subtitle files Jellyfin lists for the video: only those count in <see cref="Entry.Sidecars"/>,
    /// so one Jellyfin hasn't noticed yet lifts the skip again later instead of being part of it.</param>
    public void RecordPermanent(string mediaPath, string reason, IEnumerable<string>? listed = null)
    {
        lock (_lock)
        {
            var (size, mtime) = Stamp(mediaPath);
            _entries[mediaPath] = new Entry { Size = size, MTimeTicks = mtime, Attempts = MaxAttempts, LastError = reason, LastAttemptUtc = DateTime.UtcNow,
                Version = _version, Permanent = true, Sidecars = BuiltInOnly(reason) ? Sidecars(mediaPath, listed) : null };
            Save();
        }
    }

    private static readonly string[] VideoExtensions =
        { ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".ts", ".m2ts", ".mts", ".webm", ".mpg", ".mpeg", ".flv", ".iso", ".vob", ".ogv", ".3gp" };

    // no ".idx": Jellyfin lists a VobSub pair by its .sub, so with the index counted the folder never matched the listed
    // files and a skipped video was redone every run (run 236); the .sub changes with it anyway
    private static readonly string[] SubtitleExtensions = { ".srt", ".ass", ".ssa", ".vtt", ".sub", ".sup", ".smi" };

    /// <summary>The subtitle files beside a video (its name followed by anything, Asubz's own left out), as names and sizes;
    /// "" when there are none or the folder can't be read.</summary>
    public static string Sidecars(string mediaPath, IEnumerable<string>? onlyThese = null)
    {
        try
        {
            var dir = Path.GetDirectoryName(mediaPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return "";
            var stem = Path.GetFileNameWithoutExtension(mediaPath);
            var only = onlyThese?.Select(Path.GetFileName).ToHashSet(PathCompare.Comparer);
            var files = new DirectoryInfo(dir).EnumerateFiles(stem + "*").ToList();
            // another video whose name starts with this one's ("Film (2020) - 4K.mkv" beside "Film (2020).mkv") owns the
            // subtitles named after it: counted here they never matched the listed ones, so the skip was lifted and the
            // video's audio read again on every run (run 150)
            var others = files.Where(f => VideoExtensions.Contains(f.Extension.ToLowerInvariant()))
                .Select(f => Path.GetFileNameWithoutExtension(f.Name)).Where(o => o.Length > stem.Length).ToList();
            var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Join("|", files
                .Where(f => SubtitleExtensions.Contains(f.Extension.ToLowerInvariant()) && !f.Name.Contains(".asubz.", StringComparison.OrdinalIgnoreCase)
                            && !others.Any(o => f.Name.StartsWith(o, cmp))
                            && (only is null || only.Contains(f.Name)))
                .Select(f => $"{f.Name}:{f.Length}").OrderBy(x => x, StringComparer.Ordinal));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return ""; }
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
