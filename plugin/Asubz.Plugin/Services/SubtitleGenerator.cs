using Asubz.Plugin.Configuration;
using Asubz.Plugin.Local;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Asubz.Plugin.Services;

/// <summary>The item can't be processed as it is (wrong language for the built-in engine, no speech): not an error,
/// remembered so it isn't retried until the file changes.</summary>
public class SkipItemException(string reason) : Exception(reason);

/// <summary>The speech isn't English (the built-in engine's language check): subtitles burned into the picture may still
/// be read.</summary>
public sealed class NotEnglishException(string reason) : SkipItemException(reason);

/// <summary>Jellyfin hasn't read the file's streams yet (a video just added): try again later, not a failure.</summary>
/// <summary>The audio read is much shorter than the video: a file cut off, or a read that broke off on the share.
/// Counted as an ordinary failure, so a one-off bad read doesn't set a sound video aside for good (run 270).</summary>
public sealed class IncompleteFileException(string reason) : Exception(reason);

public sealed class ItemNotReadyException(string reason, bool unread = false) : Exception(reason)
{
    /// <summary>Jellyfin lists no streams at all for the video: it hasn't read the file (or failed to), and won't on its
    /// own while the file stays as it is.</summary>
    public bool Unread { get; } = unread;
}

/// <summary>Work on the item was stopped because someone started watching (pause while playing): redo it later, not a failure.</summary>
public sealed class YieldException(string reason) : Exception(reason);

/// <summary>Reports immediately on the caller's thread (Progress&lt;T&gt; posts later and can arrive after "100 %").</summary>
public sealed class SyncProgress(Action<double> report) : IProgress<double>
{
    public void Report(double value) => report(value);
}

/// <summary>Generates missing subtitles for one item. Shared by the scheduled task and the new-item auto processor;
/// a gate makes sure only one item is extracted/transcribed at a time.</summary>
public sealed class SubtitleGenerator : IDisposable
{
    private readonly IMediaSourceManager _sources;
    private readonly IMediaEncoder _encoder;
    private readonly IHttpClientFactory _http;
    private Notifier? _notify;

    /// <summary>Messages to the webhook set on the settings page.</summary>
    public Notifier Notify => _notify ??= new Notifier(_http, _log);
    private readonly ILogger<SubtitleGenerator> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private FailureStore? _failures;
    private GeneratedStore? _generated;
    private ModelStore? _models;
    /// <summary>Translation models kept loaded between videos; any further language's model is released right after
    /// use. Run 126: each takes about 450 MB once loaded (the Norwegian one 350 MB), so all nine languages would hold
    /// about 4 GB beside the speech model; reloading takes 0.5 s (7 s for Norwegian).</summary>
    public const int KeptTranslations = 2;

    /// <summary>Loaded models, kept between the videos of a batch and released after 2 idle minutes.</summary>
    public ModelCache Loaded { get; } = new(TimeSpan.FromMinutes(2));

    public void Dispose() => Loaded.Dispose();

    /// <param name="monitor">Jellyfin's folder watcher. Told about each subtitle file Asubz writes, so it doesn't react:
    /// a new file in a movie's folder made it re-scan the whole movie library a minute later (run 36: ~690 films over
    /// the network share per subtitle written). The item itself is refreshed by <see cref="ItemRefresher"/>.</param>
    /// <param name="segments">Jellyfin's intro and credits markers (media segments), for <see cref="PluginConfiguration.SkipIntrosAndCredits"/>.</param>
    public SubtitleGenerator(IMediaSourceManager sources, IMediaEncoder encoder, IHttpClientFactory http, ILogger<SubtitleGenerator> log,
        ILibraryMonitor? monitor = null, MediaBrowser.Controller.MediaSegments.IMediaSegmentManager? segments = null, ILibraryManager? library = null)
    {
        _sources = sources; _encoder = encoder; _http = http; _log = log; _monitor = monitor; _segments = segments; _library = library;
    }

    private readonly MediaBrowser.Controller.MediaSegments.IMediaSegmentManager? _segments;
    private readonly ILibraryManager? _library;

    /// <summary>The video's own English subtitles, read and checked (timing corrected, run 89), as the source when the
    /// speech can't be transcribed (a language the built-in engine doesn't know) and the setting is on. Null otherwise:
    /// Asubz's set is made from its own English (2 Jan 2027).</summary>
    private async Task<List<Cue>?> OwnEnglishAsync(BaseItem item, EnglishText? english, AudioCandidate audio, PluginConfiguration cfg,
        List<string> missing, string otherwise, CancellationToken ct)
    {
        if (english is null || !cfg.TranslateFromSubtitles || missing.Count == 0) return null;
        List<Cue>? got; string why;
        using (Loaded.Use())   // the text reader of image subtitles stays loaded while it reads
            (got, why) = await EnglishReader(Threads(cfg)).ReadAsync(item.Path, english, item.RunTimeTicks, ct, _yieldWhen, () => CastNames(item)).ConfigureAwait(false);
        if (got is null)
        {
            _log.LogInformation("Asubz: {Path}: not using the English subtitles ({Which}): {Why}{Then}", item.Path, english.Label, why, otherwise);
            return null;
        }
        _log.LogInformation("Asubz: {Path}: translating from the video's English subtitles ({Which}, {Cues} cues)", item.Path, english.Label, got.Count);
        if (!cfg.CheckSubtitleTiming || item.RunTimeTicks is not > 0 || Local.NativeLoader.NativePath() is null) return got;
        try
        {
            var (fixedCues, note, applied) = await SubtitleSync.CheckAsync(_encoder.EncoderPath, TempFolder, item.Path, audio,
                TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalSeconds, got, ct).ConfigureAwait(false);
            _log.LogInformation("Asubz: {Path}: English subtitles {Note}", item.Path, note);
            if (applied is not null && cfg.FixEnglishSubtitleTiming && english is { ExternalPath: { } file, Image: false }
                && Path.GetExtension(file).Equals(".srt", StringComparison.OrdinalIgnoreCase))
                FixEnglishFile(item, file, applied);
            return fixedCues;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogInformation("Asubz: {Path}: could not check the English subtitles' timing ({Error}); kept as they are", item.Path, e.Message);
            return got;
        }
    }

    /// <summary>The English .srt corrected in place (<see cref="SubtitleSync.Retime"/>), the file as it was kept beside it.
    /// Never fails the video: the translations are made from the corrected copy either way.</summary>
    private void FixEnglishFile(BaseItem item, string file, SubtitleSync.Result r)
    {
        var tmp = file + ".asubz-tmp";
        var original = SubtitleSync.OriginalPath(file);
        foreach (var p in new[] { tmp, original, file }) _monitor?.ReportFileSystemChangeBeginning(p);
        try
        {
            if (!RetimeInPlace(file, r)) return;
            _log.LogInformation("Asubz: {Path}: timing of {File} corrected in the file (the file as it was: {Original})", item.Path, Path.GetFileName(file), Path.GetFileName(SubtitleSync.OriginalPath(file)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.LogInformation("Asubz: {Path}: could not correct {File} ({Error}); the translations are timed right", item.Path, Path.GetFileName(file), e.Message);
            try { File.Delete(tmp); } catch (Exception) { /* nothing written */ }
        }
        finally
        {
            foreach (var p in new[] { tmp, original, file }) QuietPaths.Done(_monitor, p);
        }
    }

    /// <summary>Writes the corrected file (through a temporary one) and keeps the file as it was beside it: only the first
    /// time, so a file corrected again (a language added later, "Make again") keeps its true original. It was overwritten
    /// with the once-corrected file each time (run 274). False when nothing changes.</summary>
    public static bool RetimeInPlace(string file, SubtitleSync.Result r)
    {
        var before = File.ReadAllBytes(file);
        var after = SubtitleSync.Retime(before, r);
        if (after.AsSpan().SequenceEqual(before)) return false;
        var original = SubtitleSync.OriginalPath(file);
        // kept only while it is this file before our corrections (the same lines, other times): a file replaced since
        // (Bazarr fetched another) gets its own
        if (!File.Exists(original) || !SameLines(File.ReadAllBytes(original), before)) File.WriteAllBytes(original, before);
        var tmp = file + ".asubz-tmp";
        File.WriteAllBytes(tmp, after);
        File.Move(tmp, file, overwrite: true);
        return true;
    }

    private static bool SameLines(byte[] a, byte[] b) =>
        Srt.Read(Srt.Decode(a), sort: false).Select(c => c.Text).SequenceEqual(Srt.Read(Srt.Decode(b), sort: false).Select(c => c.Text));

    /// <summary>Cue edges moved onto the video's shot changes (<see cref="ShotChanges"/>). Never fails the video: when the
    /// cuts can't be found, the cues stay as they are.</summary>
    private async Task<List<Cue>> ShotChangesAsync(BaseItem item, List<Cue> cues, ShotChangeReader.Background shots, CancellationToken ct)
    {
        try
        {
            List<double> cuts; TimeSpan took;
            try { cuts = await shots.Cuts.ConfigureAwait(false); took = shots.Took; }
            catch (YieldException)
            {
                // someone watched while the speech was transcribed (which goes on at low priority): looked for now, and
                // the job yields only if they are still watching, as before the cuts were looked for alongside
                var started = DateTime.UtcNow;
                cuts = await ShotChangeReader.ReadAsync(_encoder.EncoderPath, item.Path, ct, _yieldWhen).ConfigureAwait(false);
                took = DateTime.UtcNow - started;
            }
            var snapped = ShotChanges.Snap(cues, cuts);
            _log.LogInformation("Asubz: {Path}: {Cuts} shot changes in {Sec:F0} s; {Moved} cues timed to them", item.Path, cuts.Count,
                took.TotalSeconds, snapped.Zip(cues).Count(p => p.First.Start != p.Second.Start || p.First.End != p.Second.End));
            return snapped;
        }
        catch (Exception e) when (e is not OperationCanceledException and not YieldException)
        {
            _log.LogInformation("Asubz: {Path}: shot changes not found ({Error}); cues keep the speech timing", item.Path, e.Message);
            return cues;
        }
    }

    private const int MaxRoles = 60;

    /// <summary>The character names of the video's cast (an episode's and its series'), for <see cref="Names.Fix"/>.</summary>
    private List<string> CastNames(BaseItem item) => Names.FromRoles(CastRoles(item));

    /// <summary>The roles of the video's cast: the episode's own first, then the series' main cast.</summary>
    private List<string?> CastRoles(BaseItem item)
    {
        if (_library is null) return new();
        try
        {
            // actors only (a writer's "role" is "Teleplay"), the episode's own first, then the series' main cast: a long
            // series lists hundreds of guest roles, and every name is a word that could be changed
            static IEnumerable<string?> Roles(IEnumerable<MediaBrowser.Controller.Entities.PersonInfo> people) => people
                .Where(p => p.Type is Jellyfin.Data.Enums.PersonKind.Actor or Jellyfin.Data.Enums.PersonKind.GuestStar)
                .Select(p => p.Role);
            var roles = Roles(_library.GetPeople(item)).ToList();
            if (item is MediaBrowser.Controller.Entities.TV.Episode { Series: { } series }) roles.AddRange(Roles(_library.GetPeople(series)).Take(30));
            return roles.Take(MaxRoles).ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogDebug("Asubz: {Path}: no cast ({Error})", item.Path, e.Message);
            return new();
        }
    }

    /// <summary>Intro and credits stretches (seconds) as Jellyfin's media segments mark them, and the credits alone (where
    /// a film's scenes during and after the credits are spoken); empty when none are known.</summary>
    private async Task<(List<(double A, double B)> All, List<(double A, double B)> Credits)> IntroCreditsAsync(BaseItem item, PluginConfiguration cfg)
    {
        if (!cfg.SkipIntrosAndCredits || _segments is null || _library is null) return (new(), new());
        try
        {
            var segs = await _segments.GetSegmentsAsync(item, new[] { Jellyfin.Database.Implementations.Enums.MediaSegmentType.Intro,
                Jellyfin.Database.Implementations.Enums.MediaSegmentType.Outro }, _library.GetLibraryOptions(item), true).ConfigureAwait(false);
            var spans = segs.Select(s => (A: TimeSpan.FromTicks(s.StartTicks).TotalSeconds, B: TimeSpan.FromTicks(s.EndTicks).TotalSeconds,
                    Credits: s.Type == Jellyfin.Database.Implementations.Enums.MediaSegmentType.Outro))
                .Where(s => s.B > s.A).ToList();
            return (spans.Select(s => (s.A, s.B)).ToList(), spans.Where(s => s.Credits).Select(s => (s.A, s.B)).ToList());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log.LogDebug("Asubz: {Path}: no intro/credits markers ({Error})", item.Path, e.Message);
            return (new(), new());
        }
    }

    private readonly ILibraryMonitor? _monitor;

    private static string DataFolder => Plugin.Instance?.DataFolderPath ?? Path.Combine(Path.GetTempPath(), "asubz");

    public FailureStore Failures => _failures ??= new FailureStore(DataFolder);

    /// <summary>How sure the speech model was, per video (the plugin page).</summary>
    public QualityStore Quality => _quality ??= new QualityStore(DataFolder);
    private QualityStore? _quality;

    /// <summary>The subtitle files this plugin wrote (replaced videos, deleted subtitles, orphans).</summary>
    public GeneratedStore Generated => _generated ??= new GeneratedStore(DataFolder) { Monitor = _monitor, Adopted = (was, now) => Quality.Moved(was, now) };

    private static string TempFolder => Plugin.Instance?.TempFolder ?? Path.GetTempPath();

    /// <summary>Free bytes on the temp folder's drive (null: unknown); replaceable in tests.</summary>
    public static Func<string, long?> FreeBytes { get; set; } = dir =>
    {
        try { return new DriveInfo(Path.GetFullPath(dir)).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    };

    /// <summary>Why the extracted audio would not fit, or null. 16 kHz 16-bit: 115 MB per hour and track (surround goes
    /// to the built-in engine as two tracks, ~690 MB for a 3-hour film), plus <see cref="ModelStore.DiskMargin"/> so
    /// Jellyfin's transcodes and database are not starved. Unknown run time counts as 3 hours.</summary>
    public static string? TempShortfall(long? free, long? runTimeTicks, int tracks)
    {
        if (free is not { } f) return null;
        var hours = runTimeTicks is > 0 ? TimeSpan.FromTicks(runTimeTicks.Value).TotalHours : 3.0;
        var need = (long)(hours * 3600 * LocalTranscriber.SampleRate * 2 * tracks * 1.05) + ModelStore.DiskMargin;
        return f >= need ? null
            : $"not enough free disk space for the extracted audio in {TempFolder} ({f / 1048576} MB free, {need / 1048576} MB needed)";
    }

    /// <summary>Removes extracted audio (asubz-*.wav/.flac, up to ~230 MB per film) left behind when Jellyfin was stopped or
    /// crashed mid-job. Only files older than <paramref name="olderThan"/>: a running job reads and deletes its own file
    /// within minutes. Returns how many were removed.</summary>
    /// <summary>What Asubz writes to the temp folder: extracted audio (.wav, .flac; "asubz-sync-" for the timing check) and
    /// a video's own subtitles read out of it (.srt, .sup). Run 211: only .wav and .flac named asubz-&lt;id&gt; were removed,
    /// so after a job cut off by a restart the others (a Blu-ray's image subtitles: up to a few hundred MB) stayed.</summary>
    private static readonly HashSet<string> TempExtensions = new(StringComparer.OrdinalIgnoreCase) { ".wav", ".flac", ".srt", ".sup" };

    public static int CleanTempFiles(string folder, TimeSpan olderThan, DateTime nowUtc)
    {
        var n = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "asubz-*.*"))
            {
                if (!TempExtensions.Contains(Path.GetExtension(f))) continue;
                var id = Path.GetFileNameWithoutExtension(f)["asubz-".Length..];
                if (id.StartsWith("sync-", StringComparison.Ordinal)) id = id["sync-".Length..];
                if (!Guid.TryParseExact(id, "N", out _)) continue;   // only our own names
                try
                {
                    if (nowUtc - File.GetLastWriteTimeUtc(f) < olderThan) continue;
                    File.Delete(f); n++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use or not ours to delete */ }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { }
        return n;
    }

    /// <summary><see cref="CleanTempFiles(string, TimeSpan, DateTime)"/> on the plugin's temp folder, logging what it did.</summary>
    /// <summary>Deletes a temporary file, trying again for a few seconds: just after ffmpeg exits, the file can still be
    /// held for a moment (a virus scanner looking at the newly closed file), and one try then left it behind.</summary>
    public static bool TryDelete(string path, int attempts = 10, int waitMs = 300)
    {
        for (var i = 1; ; i++)
        {
            try { if (File.Exists(path)) File.Delete(path); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (i >= attempts) return false;
                Thread.Sleep(waitMs);
            }
        }
    }

    public void CleanTempFiles()
    {
        var n = CleanTempFiles(TempFolder, TimeSpan.FromHours(12), DateTime.UtcNow);
        if (n > 0) _log.LogInformation("Asubz: removed {Count} leftover temporary audio file(s) from {Folder}", n, TempFolder);
    }

    public ModelStore Models => _models ??= new ModelStore(Path.Combine(DataFolder, "models"), CreateDownloadClient(), _log);

    private HttpClient CreateDownloadClient()
    {
        var c = _http.CreateClient("AsubzModels");
        c.Timeout = Timeout.InfiniteTimeSpan;   // the encoder is ~600 MB; cancellation comes from the task's token
        return c;
    }

    /// <summary>Sentences translated per batch by the built-in translator (about 4× faster than one at a time).</summary>
    /// <summary>Sentences translated together (sorted by length). Run 145: 32 against 8 is 2.5× faster (an episode's
    /// Swedish and Spanish ~35 → ~14 s) at the same quality: FLORES-200 chrF++ sv 64.95 / 64.95, es 52.42 / 52.43
    /// (paired bootstrap 51% / 56%: a coin flip), four episodes against their official subtitles 66.31 → 66.35 /
    /// 65.89 → 65.92. One at a time (5× slower) was not significantly better (sv 65.12, bootstrap 93%; es 52.44).
    /// The wording does depend on the batch: the int8 models quantize their activations per batch.</summary>
    public const int TranslateBatch = 32;

    public static List<string> WantedLanguages(PluginConfiguration cfg)
    {
        var w = new List<string>();
        if (cfg.GenerateEnglish) w.Add("en");
        if (cfg.GenerateSwedish) w.Add("sv");
        if (cfg.GenerateSpanish) w.Add("es");
        foreach (var l in Local.Languages.More)
            if (cfg.MoreLanguages?.Contains(l.Code, StringComparer.OrdinalIgnoreCase) == true) w.Add(l.Code);
        return w;
    }

    /// <summary>The wanted languages the engine in use can make now: a GPU engine that refused a newer language lately
    /// isn't asked for it (run 124), and its files aren't removed for remaking (run 127).</summary>
    public static List<string> MakeableLanguages(PluginConfiguration cfg)
    {
        var wanted = WantedLanguages(cfg);
        if (cfg.UseRemoteEngine && EngineClient.Refused(cfg.EngineUrl) is { Count: > 0 } refused)
            wanted.RemoveAll(l => refused.Contains(l, StringComparer.OrdinalIgnoreCase));
        return wanted;
    }

    public static int Threads(PluginConfiguration cfg) =>
        cfg.CpuThreads > 0 ? Math.Min(cfg.CpuThreads, Environment.ProcessorCount) : Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>.strm (a link to a stream, not a file ffmpeg can read here) and disc images are never processed.</summary>
    private static readonly string[] NotVideoFiles = { ".strm", ".iso", ".img" };

    /// Multi-part films (Film-cd1/-cd2 stacked into one item) are skipped, as documented: only the first part would be
    /// transcribed and its subtitle would cover part one only.
    public static bool IsCandidate(BaseItem item) =>
        item is MediaBrowser.Controller.Entities.Movies.Movie or MediaBrowser.Controller.Entities.TV.Episode
        && !item.IsVirtualItem && !item.IsShortcut && !string.IsNullOrEmpty(item.Path)
        && !(item is Video { AdditionalParts.Length: > 0 })
        && !NotVideoFiles.Contains(Path.GetExtension(item.Path), StringComparer.OrdinalIgnoreCase)
        && File.Exists(item.Path);

    /// <summary>Jellyfin's per-item metadata folder, where subtitles go when the media folder is read-only.</summary>
    public static string? MetadataFolder(BaseItem item)
    {
        try { return item.GetInternalMetadataPath() is { Length: > 0 } p ? p : null; }
        catch (Exception) { return null; }
    }

    /// <summary>Every place a subtitle of ours for this language can be: both naming styles, media and metadata folder.</summary>
    public static IEnumerable<string> OurPaths(string mediaPath, string lang, PluginConfiguration cfg, string? metadataFolder)
    {
        foreach (var folder in metadataFolder is null ? new string?[] { null } : new[] { null, metadataFolder })
        {
            yield return SubtitleNaming.PathFor(mediaPath, lang, cfg.TagGeneratedFiles, folder);
            yield return SubtitleNaming.PathFor(mediaPath, lang, !cfg.TagGeneratedFiles, folder);
        }
    }

    /// <summary>Languages still missing: those without a subtitle file of Asubz's own. Subtitles from anywhere else (in
    /// the video, beside it) don't count: every video gets Asubz's full set, all from the same English, and the others
    /// stay there to switch to (the user's choice, 2 Jan 2027). A file of another's at the path Asubz would write
    /// counts as present (never overwritten). With <paramref name="generated"/>: our own subtitles made for an older
    /// version of the video count as missing (they get replaced), and a language whose subtitle the user deleted counts
    /// as present (not regenerated).</summary>
    /// <param name="deletedCounts">False: a subtitle of ours the user deleted counts as missing (asked for by hand).</param>
    public static List<string> Missing(IEnumerable<MediaStream> streams, string mediaPath, PluginConfiguration cfg,
        GeneratedStore? generated = null, string? metadataFolder = null, bool deletedCounts = true)
    {
        var wanted = MakeableLanguages(cfg);
        var have = new HashSet<string>();
        foreach (var l in wanted)
            foreach (var p in OurPaths(mediaPath, l, cfg, metadataFolder))
            {
                var st = generated?.Check(p) ?? GeneratedStore.State.Unknown;
                // one of ours that moved with its video (folder renamed): ours again, not the user's (run 254)
                if (st == GeneratedStore.State.Unknown && generated is not null && File.Exists(p) && generated.Adopt(p, mediaPath, l))
                    st = generated.Check(p);
                // a file Asubz doesn't know counts only where Asubz would write (it is never overwritten): the user's
                // own Film.en.srt beside a tagged set is someone else's subtitle, not a reason to skip English
                if (st is GeneratedStore.State.Current or GeneratedStore.State.Edited || (st == GeneratedStore.State.Deleted && deletedCounts)
                    || (st == GeneratedStore.State.Unknown && PathCompare.Comparer.Equals(p, SubtitleNaming.PathFor(mediaPath, l, cfg.TagGeneratedFiles,
                        Path.GetDirectoryName(p) is { } d && !PathCompare.Comparer.Equals(d, Path.GetDirectoryName(mediaPath)) ? metadataFolder : null)) && File.Exists(p)))
                    have.Add(l);
            }
        return wanted.Where(l => !have.Contains(l)).ToList();
    }

    /// <summary>The check's findings: damaged or outdated files (<see cref="SubtitleCheck.Review"/>), and translations made
    /// from the video's own English subtitles though the speech can be transcribed (<see cref="SubtitleCheck.TranslatedFromVideoSubtitles"/>).</summary>
    public List<SubtitleCheck.Finding> CheckFindings(MediaBrowser.Controller.Library.ILibraryManager? library, PluginConfiguration? cfg, CancellationToken ct)
    {
        var all = SubtitleCheck.Review(Generated, ct);
        if (library is null || cfg is null) return all;
        var seen = new HashSet<string>(all.Select(f => f.Subtitle), PathCompare.Comparer);
        all.AddRange(SubtitleCheck.TranslatedFromVideoSubtitles(Generated, Quality, media => SpeechUsableKnown(library, media, cfg), ct)
            .Where(f => seen.Add(f.Subtitle)));
        return all;
    }

    /// <summary>Translations of ours, unchanged, made from the video's own English subtitles, when this job makes the
    /// English from the speech: they are made with it (<see cref="ProcessAsync"/>).</summary>
    public List<string> Outdated(BaseItem item, IReadOnlyList<MediaStream> streams, PluginConfiguration cfg, List<string> missing)
    {
        if (!missing.Contains("en") || !Quality.Snapshot().TryGetValue(item.Path, out var q) || q.Source != "subtitles"
            || !SpeechUsable(item, streams, cfg)) return new();
        var meta = MetadataFolder(item);
        return MakeableLanguages(cfg).Where(l => l != "en" && !missing.Contains(l)
            && OurPaths(item.Path, l, cfg, meta).Any(p => Generated.Check(p) == GeneratedStore.State.Current)).ToList();
    }

    /// <summary>Whether Asubz would transcribe this video's speech (so its own English is the source): English or
    /// untagged audio, speech the multilingual model knows, or any speech with the GPU engine. A video Jellyfin can't
    /// look up counts as no: the lookup that threw broke the whole check (run 329).</summary>
    private bool SpeechUsableKnown(MediaBrowser.Controller.Library.ILibraryManager library, string media, PluginConfiguration cfg)
    {
        try { return library.FindByPath(media, false) is { } item && SpeechUsable(item, _sources.GetMediaStreams(item.Id), cfg); }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException) { return false; }
    }

    /// <summary>As the job decides it (<see cref="ProcessAsync"/>): the audio track the engine would take, and whether its
    /// speech is transcribed.</summary>
    public static bool SpeechUsable(BaseItem item, IReadOnlyList<MediaStream> streams, PluginConfiguration cfg)
    {
        if (cfg.UseRemoteEngine) return true;
        var numbering = streams.Select(s => (s.Index, s.IsExternal)).ToList();
        var audio = StreamPicker.Pick(streams.Where(s => s.Type == MediaStreamType.Audio && !s.IsExternal).Select(s =>
            new AudioCandidate(StreamPicker.FileIndex(s.Index, numbering), s.Language, s.Channels ?? 2, s.IsDefault, s.Title, false)).ToList(), "en");
        if (audio is null) return false;
        var released = StreamPicker.LanguageUnknown(audio) ? StreamPicker.ReleaseLanguage(item.Path) : null;
        var english = released is null && (StreamPicker.LanguageUnknown(audio) || StreamPicker.IsLanguage(audio, "en"));
        return english || (cfg.TranscribeOtherLanguages && SpokenLanguage(item, audio) is not null);
    }

    /// <summary>True when one of our subtitles for this item was made for an earlier version of the video.</summary>
    public bool HasStale(BaseItem item, PluginConfiguration cfg)
    {
        var meta = MetadataFolder(item);
        return WantedLanguages(cfg).SelectMany(l => OurPaths(item.Path, l, cfg, meta))
            .Any(p => Generated.IsOurs(p) && Generated.Check(p) == GeneratedStore.State.Stale);
    }

    public List<string> Missing(BaseItem item, PluginConfiguration cfg, bool deletedCounts = true) =>
        Missing(_sources.GetMediaStreams(item.Id), item.Path, cfg, Generated, MetadataFolder(item), deletedCounts);

    /// <summary>Client for the remote engine, or null when the built-in engine is used.</summary>
    public EngineClient? CreateEngine(PluginConfiguration cfg) =>
        cfg.UseRemoteEngine ? new(_http.CreateClient("Asubz"), cfg.EngineUrl, cfg.EngineApiKey, _log) : null;

    /// <param name="engine">Remote engine client, or null for the built-in engine.</param>
    /// <returns>true when subtitles were written. Throws on failure (recorded in <see cref="Failures"/>).</returns>
    private volatile string? _current;
    private Func<bool>? _yieldWhen;   // set for the item in progress (one at a time, under _gate)

    /// <summary>The video being processed right now, or null (for the settings page).</summary>
    public string? Current => _current;

    /// <param name="yieldWhen">Checked every few seconds while the file is read over the network: when it turns true the
    /// read stops and <see cref="YieldException"/> is thrown (someone started watching; "Generate now" passes none).</param>
    public async Task<bool> ProcessAsync(BaseItem item, EngineClient? engine, IProgress<double>? progress, CancellationToken ct,
        Func<bool>? yieldWhen = null)
    {
        var cfg = Plugin.Instance?.Configuration ?? throw new InvalidOperationException("Asubz is not initialised");
        if (!IsCandidate(item) || Failures.ShouldSkip(item.Path, engine is not null, cfg.TranscribeOtherLanguages)) return false;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        _current = item.Path;
        _yieldWhen = yieldWhen;
        try
        {
            var streams = _sources.GetMediaStreams(item.Id);
            // re-check inside the gate (the other worker may have done it), with the same rules as the callers' check:
            // without them a subtitle the user deleted was made again, and one in the metadata folder was redone each time
            var missing = Missing(streams, item.Path, cfg, Generated, MetadataFolder(item));
            if (missing.Count == 0) return false;
            // the English is made from the speech now, but translations of ours came from the video's own English: they
            // are made again with it, or the set would disagree (and the quality record, now "transcribed", would hide
            // them from the check). Seen: "Generate now" made only the English of a film (2 Jan 2027)
            var replace = Outdated(item, streams, cfg, missing);
            missing.AddRange(replace);
            // the other worker may also have just skipped it (not English, no speech) while this one waited: without this
            // the same video was transcribed whole a second time to be skipped again (run 251)
            if (Failures.ShouldSkip(item.Path, engine is not null, cfg.TranscribeOtherLanguages)) return false;

            // external audio files have their own index space; only streams inside the media file can be mapped, and by
            // their number in the file, not Jellyfin's (which counts external subtitle files first)
            var numbering = streams.Select(s => (s.Index, s.IsExternal)).ToList();
            var candidates = streams.Where(s => s.Type == MediaStreamType.Audio && !s.IsExternal).Select(s =>
                new AudioCandidate(StreamPicker.FileIndex(s.Index, numbering), s.Language, s.Channels ?? 2, s.IsDefault, s.Title, false)).ToList();
            // the built-in engine only understands English: prefer an English track (e.g. the original under a default dub)
            var audio = StreamPicker.Pick(candidates, engine is null ? "en" : null);
            // a video just added can be offered before Jellyfin has read its streams (seen: "The Cat in the Hat", 5 min
            // after it arrived, had English 5.1 audio but no streams listed yet)
            if (audio is null) throw new ItemNotReadyException("Jellyfin lists no audio stream for it (yet)", unread: streams.Count == 0);
            // untagged audio is taken as English, unless the release name says otherwise (Parakeet turns Swedish
            // speech into English-sounding nonsense, which would then be translated)
            var released = engine is null && StreamPicker.LanguageUnknown(audio) ? StreamPicker.ReleaseLanguage(item.Path) : null;
            string? notEnglish = null;
            var english = EnglishText.Pick(streams, item.Path, Generated);
            if (engine is null && (released is not null || (!StreamPicker.LanguageUnknown(audio) && !StreamPicker.IsLanguage(audio, "en"))))
            {
                var what = released is not null ? $"untagged audio, {released} by the release name" : $"audio is in '{audio.Language}'";
                notEnglish = cfg.TranscribeOtherLanguages && SpokenLanguage(item, audio) is null
                    ? $"{what}; the built-in engine doesn't transcribe this language (the GPU engine handles every language)"
                    : $"{what}; the built-in engine only transcribes English (the GPU engine handles other languages)";
                // speech in a European language the multilingual model knows is transcribed (run 119), and failing that
                // a foreign film's own English subtitles are the source (550 videos here, run 113)
                if (!cfg.ReadBurnedInSubtitles && !(english is not null && cfg.TranslateFromSubtitles)
                    && !(cfg.TranscribeOtherLanguages && SpokenLanguage(item, audio) is not null))
                {
                    Failures.RecordPermanent(item.Path, notEnglish, ListedSubtitleFiles(streams));
                    _log.LogInformation("Asubz: {Path}: skipped, {Reason}", item.Path, notEnglish);
                    return false;
                }
                // English subtitles burned into the picture can still be read (BuiltInAsync); else skipped as before
            }

            string? tmp = null;
            var written = new List<string>();
            var madeLangs = new List<string>();
            try
            {
                progress?.Report(0);
                // our subtitles made for the previous version of a replaced video go first
                foreach (var lang in missing)
                    foreach (var p in OurPaths(item.Path, lang, cfg, MetadataFolder(item)))
                        if (Generated.RemoveStale(p)) _log.LogInformation("Asubz: removed {Path}, made for an earlier version of the video", p);
                var before = PathCompare.Stamp(item.Path);
                var srts = engine is null
                    ? await BuiltInAsync(item, audio, cfg, missing, english, f => tmp = f, progress, ct, notEnglish).ConfigureAwait(false)
                    : await RemoteAsync(item, audio, engine, cfg, missing, f => tmp = f, progress, ct).ConfigureAwait(false);

                // replaced meanwhile (Sonarr upgraded it during the work): these subtitles belong to the old file, but
                // were recorded against the new one and never made again (run 280). Made from the new file later
                if (PathCompare.Stamp(item.Path) != before)
                    throw new ItemNotReadyException("the video was replaced while its subtitles were being made");
                var empty = new List<string>();
                foreach (var lang in missing)
                {
                    if (!srts.TryGetValue(lang, out var srt)) continue;
                    // every line dropped (translations that came back blank, lines with no length): an empty file is
                    // what the check calls damaged, and remaking it gave the same file again (run 276)
                    if (Srt.Read(srt, sort: false).Count == 0) { empty.Add(lang); continue; }
                    if (replace.Contains(lang))   // only now, with the new one ready: a job that fails keeps the old
                        foreach (var p in OurPaths(item.Path, lang, cfg, MetadataFolder(item)))
                            if (Generated.RemoveForRemake(p)) _log.LogInformation("Asubz: replacing {Path}, translated from the video's own English", p);
                    var dest = await WriteSubtitleAsync(item, lang, srt, cfg, ct).ConfigureAwait(false);
                    if (dest is not null) { written.Add(dest); madeLangs.Add(lang); }
                }
                if (empty.Count > 0)
                {
                    var why = $"the {string.Join(", ", empty)} subtitles came out with no lines";
                    Failures.RecordFailure(item.Path, why);
                    _log.LogWarning("Asubz: {Path}: {Why}; not written, tried again on a later run", item.Path, why);
                }
                else Failures.RecordSuccess(item.Path);
                progress?.Report(100);
                if (written.Count > 0)
                    Notify.Send(cfg.NotifyUrl, "written", item, madeLangs);
                return written.Count > 0;
            }
            catch (SkipItemException e)
            {
                Failures.RecordPermanent(item.Path, e.Message, ListedSubtitleFiles(streams));
                _log.LogInformation("Asubz: {Path}: skipped, {Reason}", item.Path, e.Message);
                return false;
            }
            catch (IncompleteFileException e)
            {
                Failures.RecordFailure(item.Path, e.Message);
                var tries = Failures.Snapshot().TryGetValue(item.Path, out var f) ? f.Attempts : 1;
                _log.LogInformation("Asubz: {Path}: skipped, {Reason} (try {N} of {Max}; then left until the file changes)",
                    item.Path, e.Message, tries, FailureStore.MaxAttempts);
                return false;
            }
            catch (OperationCanceledException) { throw; }
            catch (YieldException) { throw; }   // someone started watching: redone later, not this file's fault
            catch (EngineUnavailableException) { throw; }   // engine outage / model download: not this file's fault
            // waits for another run (too long for the memory free now, the engine refusing every language asked): before,
            // thrown in here, it was also recorded as the video's failure (run 262)
            catch (ItemNotReadyException) { throw; }
            // a full disk (the subtitle's folder, or the temp folder the audio goes to) is the server's trouble, not the
            // video's: counted against it, three nights of that skipped the video as if it were broken (run 261)
            catch (Exception e) when (DiskFull(e))
            {
                throw new EngineUnavailableException($"the disk is full ({e.Message.Split('\n')[0].Trim()}); free some space", e);
            }
            // memory ran out while it worked (other programs took it meanwhile, or the estimate fell short): not the
            // video's fault either; it waits for another run (run 262)
            catch (Exception e) when (OutOfMemory(e))
            {
                Loaded.Expire();   // whatever was loaded may be half built
                throw new ItemNotReadyException($"memory ran out while it was transcribed ({e.Message.Split('\n')[0].Trim()})");
            }
            catch (Exception e)
            {
                Failures.RecordFailure(item.Path, e.Message);
                Notify.Send(cfg.NotifyUrl, "failed", item, missing, e.Message.Split('\n')[0]);
                throw;
            }
            finally
            {
                // cleanup must never replace the real error (a locked temp file on Windows, say)
                if (tmp is not null && !TryDelete(tmp)) _log.LogDebug("Asubz: could not delete {Tmp}; removed at the next run", tmp);
                foreach (var l in missing)
                    foreach (var t in OurPaths(item.Path, l, cfg, MetadataFolder(item)).Select(x => x + ".tmp"))
                        try { if (File.Exists(t)) File.Delete(t); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        finally { _current = null; _yieldWhen = null; _gate.Release(); }
    }

    private static IEnumerable<string> ListedSubtitleFiles(IEnumerable<MediaStream> streams) =>
        streams.Where(s => s.Type == MediaStreamType.Subtitle && s.IsExternal && !string.IsNullOrEmpty(s.Path)).Select(s => s.Path!);

    /// <summary>Writes next to the video, or into Jellyfin's metadata folder for the item when the media folder is
    /// read-only (NAS mounts, read-only Docker volumes). Never replaces an existing file. Returns the path or null.</summary>
    public async Task<string?> WriteSubtitleAsync(BaseItem item, string lang, string srt, PluginConfiguration cfg, CancellationToken ct)
    {
        var meta = MetadataFolder(item);
        foreach (var folder in meta is null ? new string?[] { null } : new[] { null, meta })
        {
            var dest = SubtitleNaming.PathFor(item.Path, lang, cfg.TagGeneratedFiles, folder);
            if (File.Exists(dest))
            {
                _log.LogInformation("Asubz: {Dest} already exists, left as it is", dest);
                return null;
            }
            _monitor?.ReportFileSystemChangeBeginning(dest + ".tmp");
            _monitor?.ReportFileSystemChangeBeginning(dest);
            try
            {
                if (folder is not null) Directory.CreateDirectory(folder);
                // on the disk before the rename: after a power cut an empty file would read as edited by the user (its
                // content no longer the recorded one) and never be made again (run 190)
                await using (var fs = new FileStream(dest + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
                {
                    await fs.WriteAsync(new System.Text.UTF8Encoding(false).GetBytes(srt), ct).ConfigureAwait(false);
                    fs.Flush(flushToDisk: true);
                }
                File.Move(dest + ".tmp", dest, overwrite: false);
                Generated.Record(dest, item.Path, lang, srt);
                _log.LogInformation("Asubz: wrote {Dest}", dest);
                return dest;
            }
            catch (Exception e) when ((e is UnauthorizedAccessException || (e is IOException && !File.Exists(dest))) && folder is null && meta is not null)
            {
                _log.LogInformation("Asubz: cannot write next to {Path} ({Error}); using Jellyfin's metadata folder", item.Path, e.Message);
                try { File.Delete(dest + ".tmp"); } catch (Exception) { /* nothing written */ }
            }
            finally
            {
                QuietPaths.Done(_monitor, dest + ".tmp");
                QuietPaths.Done(_monitor, dest);
            }
        }
        return null;
    }

    /// <summary>The error says a disk is full: Windows' ERROR_DISK_FULL / ERROR_HANDLE_DISK_FULL, Linux's ENOSPC (28), or
    /// ffmpeg's own words for it.</summary>
    public static bool DiskFull(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is IOException && ((e.HResult & 0xFFFF) is 0x70 or 0x27 || (!OperatingSystem.IsWindows() && e.HResult == 28))) return true;
            if (e.Message.Contains("No space left on device", StringComparison.OrdinalIgnoreCase)
                || e.Message.Contains("not enough space on the disk", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Free memory (respects container limits). Null when the runtime can't tell.</summary>
    public static long? FreeMemoryBytes()
    {
        var info = GC.GetGCMemoryInfo();
        if (info.TotalAvailableMemoryBytes <= 0) return null;
        return Math.Max(0, info.TotalAvailableMemoryBytes - info.MemoryLoadBytes);
    }

    /// <summary>Why this video can't be transcribed with <paramref name="free"/> bytes of memory, or null. When an hour-long
    /// video would fit, it is this video's length: it waits for another run and the rest go ahead. Before, it stopped
    /// the run, at the same video every night (newest first: a long concert just added held up the whole library, run 262).
    /// When not even that fits, the server is short of memory: the run stops.</summary>
    public static Exception? MemoryShort(long free, long samples, bool cohere)
    {
        var need = SpeechMemoryNeeded(samples, cohere);
        if (free >= need) return null;
        var text = $"not enough free memory for the built-in speech engine ({free / 1048576} MB free, about {need / 1048576} MB needed)";
        return free >= SpeechMemoryNeeded(TypicalSamples, cohere)
            ? new ItemNotReadyException(text + " for a video this long; tried again on another run")
            : new EngineUnavailableException(text + "; free some memory or use the separate engine");
    }

    /// <summary>An hour of 16 kHz audio.</summary>
    public const long TypicalSamples = 3600L * 16000;

    /// <summary>The error says memory ran out (.NET's, or ONNX Runtime's allocator).</summary>
    public static bool OutOfMemory(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
            if (e is OutOfMemoryException || (e is Microsoft.ML.OnnxRuntime.OnnxRuntimeException
                && (e.Message.Contains("bad allocation", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("bad_alloc", StringComparison.OrdinalIgnoreCase)
                    || e.Message.Contains("Failed to allocate", StringComparison.OrdinalIgnoreCase))))
                return true;
        return false;
    }

    /// <summary>Approximate peak memory of the built-in speech engine: model and ONNX Runtime buffers, plus the audio.</summary>
    public static long SpeechMemoryNeeded(long samples, bool cohere = false) =>
        (cohere ? 2900L : 1300L) * 1024 * 1024 + samples * 6;   // measured: ~1.2 GB peak for a 10-min clip, ~2.5 GB with Cohere decoding 4 chunks at a time (run 143)

    /// <summary>Why the disk can't take Cohere Transcribe 2's download plus the weights rebuilt from it, or null.</summary>
    public static string? CohereDiskShortfall(ModelStore models, Func<string, long?> freeBytes)
    {
        var dir = models.DirOf(CohereModel.Files);
        var need = models.MissingBytes(CohereModel.Files) + CohereModel.MissingBuiltBytes(dir);
        if (need == 0 || freeBytes(dir) is not long free || free >= need + ModelStore.DiskMargin) return null;
        return $"not enough disk space for the speech model (Cohere Transcribe 2 Nano): needs {need / 1048576 + 1} MB plus " +
            $"{ModelStore.DiskMargin / 1048576} MB headroom, only {free / 1048576} MB free in {dir}; free some space or choose Parakeet";
    }

    /// <summary>The files of the speech model the settings choose (<see cref="PluginConfiguration.SpeechModel"/>).</summary>
    /// <summary>The models the current settings use with the built-in engine (others may be removed from disk, run 136).
    /// The ones fetched only when a video needs them (other languages) count as used while their setting is on.</summary>
    public static List<ModelStore.ModelSet> NeededModels(PluginConfiguration cfg)
    {
        var sets = new List<ModelStore.ModelSet> { SpeechSet(cfg) };
        if (AutoSpeech(cfg)) sets.Add(ModelStore.Parakeet);   // the fallback when memory or disk is short
        sets.AddRange(WantedLanguages(cfg).Where(l => l != "en").Select(ModelStore.Translation));
        if (cfg.SpeakerDashes) sets.Add(ModelStore.Speaker);
        if (cfg.LeaveOutLyrics) sets.Add(ModelStore.Songs);
        if (cfg.ReadBurnedInSubtitles || cfg.TranslateFromSubtitles) sets.Add(ModelStore.ScreenText);   // burned-in and image subtitles
        if (cfg.TranscribeOtherLanguages) { sets.Add(ModelStore.ParakeetV3); sets.AddRange(Spoken.All.Select(l => l.ToEnglish)); }
        return sets.Distinct().ToList();
    }

    /// <summary>Removes the model folders the settings don't use; null when subtitles are being made right now (a model
    /// in use, or being downloaded, is never removed: this takes the same lock).</summary>
    public async Task<long?> RemoveUnusedModelsAsync(PluginConfiguration cfg)
    {
        if (!await _gate.WaitAsync(0).ConfigureAwait(false)) return null;
        try
        {
            Loaded.Expire();   // nothing loaded keeps a file open
            return Models.RemoveExcept(NeededModels(cfg));
        }
        finally { _gate.Release(); }
    }

    public static ModelStore.ModelSet SpeechSet(PluginConfiguration cfg) => UsesCohere(cfg) ? CohereModel.Files : ModelStore.Parakeet;

    /// <summary>The audio's language when the built-in engine can transcribe it though it isn't English: its tag, or for
    /// untagged audio the release name's ("Film.2020.SWEDiSH.1080p").</summary>
    public static Spoken.Language? SpokenLanguage(BaseItem item, AudioCandidate audio) =>
        Spoken.Find(StreamPicker.LanguageUnknown(audio) ? StreamPicker.ReleaseLanguage(item.Path) : audio.Language);

    public static bool UsesCohere(PluginConfiguration cfg) =>
        string.Equals(cfg.SpeechModel, "cohere", StringComparison.OrdinalIgnoreCase) || (AutoSpeech(cfg) && AutoPicksCohere(TotalMemoryBytes()));

    /// <summary>The lines of <paramref name="forced"/> that are still among <paramref name="burned"/> after
    /// <see cref="BurnedIn.NotHeard"/> (the same objects).</summary>
    public static List<Cue> Kept(IReadOnlyList<Cue> forced, IReadOnlyList<Cue> burned)
    {
        var left = new HashSet<Cue>(burned, ReferenceEqualityComparer.Instance);
        return forced.Where(left.Contains).ToList();
    }

    /// <summary>Series with an untagged episode already heard as English (no sample for the others, run 234).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _englishSeries = new();

    /// <summary>Series with untagged episodes heard as not English, and how many (run 296).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _foreignSeries = new();

    /// <summary>After this many untagged episodes of a series turned out not to be English, its other untagged episodes are
    /// skipped unread. Run 296: One Piece 831-853 on the server, untagged Japanese, about 2.3 minutes each (reading the
    /// audio over the share and transcribing it) to be skipped; over a thousand episodes, many nights.</summary>
    public const int ForeignSeriesAfter = 3;

    /// <summary>One more untagged episode of the series heard as not English.</summary>
    public void NoteForeignEpisode(BaseItem item)
    {
        if (SeriesOf(item) is { } s) _foreignSeries.AddOrUpdate(s, 1, (_, n) => n + 1);
    }

    /// <summary>The skip reason for an untagged episode of a series whose untagged episodes have turned out not to be
    /// English (<see cref="ForeignSeriesAfter"/> of them, none English), or null.</summary>
    public string? ForeignSeries(BaseItem item, AudioCandidate audio) =>
        StreamPicker.LanguageUnknown(audio) && SeriesOf(item) is { } s && !_englishSeries.ContainsKey(s)
        && _foreignSeries.TryGetValue(s, out var n) && n >= ForeignSeriesAfter
            ? $"untagged audio, and {n} other untagged episodes of this series weren't English (not read: tag the audio's language to have it handled)"
            : null;

    /// <summary>The series of an episode; null for a film.</summary>
    public static Guid? SeriesOf(BaseItem item) =>
        item is MediaBrowser.Controller.Entities.TV.Episode { SeriesId: var id } && id != Guid.Empty ? id : null;

    /// <summary>Length of the sample of untagged audio transcribed first, and the least audio worth sampling.</summary>
    public const int ProbeSeconds = 180, ProbeFromSeconds = 600;

    /// <summary>Three minutes from a quarter of the way in (past an opening song), for audio of 10 minutes or more; else null.</summary>
    public static short[]? ProbeSlice(short[] pcm)
    {
        const int Rate = 16000;
        if (pcm.Length < ProbeFromSeconds * Rate) return null;
        var from = pcm.Length / 4;
        return pcm[from..Math.Min(pcm.Length, from + ProbeSeconds * Rate)];
    }

    /// <summary>The skip reason when the sample is plainly not English: twice the whole-video threshold of non-Latin
    /// letters (a multilingual model writing Japanese or Russian in its own script). Weaker signs wait for the whole video.</summary>
    public static string? ProbeSaysForeign(IReadOnlyList<Word> words) =>
        LanguageCheck.NonLatinShare(words) is { } nl && nl >= 2 * LanguageCheck.NonLatinThreshold
            ? LanguageCheck.NotEnglish(null, nonLatin: nl) + " (from a 3-minute sample)"
            : null;

    /// <summary>The English file's lines: the transcript and the forced track's lines (run 223).</summary>
    public static List<Cue> EnglishFile(IReadOnlyList<Cue> transcript, IReadOnlyList<Cue> forced) =>
        forced.Count == 0 ? transcript.ToList() : BurnedIn.WithBurned(transcript, forced);

    /// <summary>"auto": the speech model chosen by the server's memory (run 137).</summary>
    public static bool AutoSpeech(PluginConfiguration cfg) => string.Equals(cfg.SpeechModel, "auto", StringComparison.OrdinalIgnoreCase);

    /// <summary>Memory from which "auto" picks Cohere Transcribe 2 Nano (it peaks at ~2.2 GB, Parakeet at ~1.2 GB; Jellyfin
    /// and transcoding need their share).</summary>
    public const long AutoCohereMemory = 8L * 1024 * 1024 * 1024 - 512L * 1024 * 1024;   // "8 GB" machines report a little less

    public static bool AutoPicksCohere(long? totalMemory) => totalMemory is long t && t >= AutoCohereMemory;

    /// <summary>The memory the runtime may use (respects container limits); null when it can't tell.</summary>
    public static long? TotalMemoryBytes() => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes is var t && t > 0 ? t : null;

    /// <summary>Free memory as Cohere would find it: the speech model loaded now (asr cache key "dir|threads") is not
    /// counted against it. Cohere already loaded: only the audio is new (null: no memory reason); Parakeet loaded: its
    /// ~1.3 GB is released on the switch. Without this, a loaded Cohere made the next video fall back, and each video
    /// unloaded one model to load the other (run 140).</summary>
    public static long? FreeForCohere(long? free, string? loadedAsr, string cohereDir, string parakeetDir) =>
        loadedAsr is null || free is null ? free
        : loadedAsr.StartsWith(cohereDir + "|", StringComparison.Ordinal) ? null
        : loadedAsr.StartsWith(parakeetDir + "|", StringComparison.Ordinal) ? free + 1300L * 1024 * 1024
        : free;

    /// <summary>With "auto", why this video can't have Cohere right now (memory or disk short), or null.</summary>
    public static string? AutoFallback(long? freeMemory, long samples, string? diskShortfall) =>
        diskShortfall is not null ? "not enough disk space for Cohere Transcribe 2's files"
        : freeMemory is long f && f < SpeechMemoryNeeded(samples, cohere: true) ? $"only {f / 1048576} MB of memory free"
        : null;

    private async Task<Dictionary<string, string>> BuiltInAsync(BaseItem item, AudioCandidate audio, PluginConfiguration cfg,
        List<string> missing, EnglishText? english, Action<string> setTmp, IProgress<double>? progress, CancellationToken ct, string? notEnglish = null)
    {
        var streams = _sources.GetMediaStreams(item.Id);
        var video = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video && !s.IsExternal);
        // intros and credits (Jellyfin's markers): theme songs and rolling credits are not dialogue
        var (skip, credits) = await IntroCreditsAsync(item, cfg).ConfigureAwait(false);
        var skipCues = skip.Select(s => new Cue(s.A, s.B, "")).ToList();
        List<Cue>? hardsub = null;
        // the video's own English subtitles only when there is no speech to transcribe: speech in a language the
        // built-in engine doesn't know. Otherwise the whole set comes from Asubz's own transcript (2 Jan 2027)
        var speechUsable = notEnglish is null || (cfg.TranscribeOtherLanguages && SpokenLanguage(item, audio) is not null);
        var fromText = speechUsable ? null : await OwnEnglishAsync(item, english, audio, cfg, missing, "", ct).ConfigureAwait(false);

        // speech that isn't English, and no English subtitles to translate: only English subtitles burned into the
        // picture can be used, looked for before any model is downloaded
        // and failing those, speech in a language the multilingual model knows is transcribed in that language (run 119)
        Spoken.Language? spoken = null;
        if (notEnglish is not null && fromText is null)
        {
            var other = cfg.TranscribeOtherLanguages ? SpokenLanguage(item, audio) : null;
            if (cfg.ReadBurnedInSubtitles)
                using (Loaded.Use())
                    hardsub = await HardsubAsync(item, video, Threads(cfg), skip, ct).ConfigureAwait(false);
            if (hardsub is null && other is null)
                throw new SkipItemException(notEnglish);
            if (hardsub is null)
            {
                spoken = other;
                _log.LogInformation("Asubz: {Path}: transcribing the {Lang} speech", item.Path, other!.Name);
            }
        }

        // check the platform before downloading 650 MB that could never be used
        if (Local.NativeLoader.NativePath() is null)
            throw new EngineUnavailableException($"the built-in speech engine has no ONNX Runtime for this platform ({Local.NativeLoader.Rid()}); use the separate GPU engine");

        // English is always transcribed; Swedish/Spanish are translated from it
        var targets = missing.Where(l => l != "en").ToList();
        var speech = spoken is not null ? ModelStore.ParakeetV3 : SpeechSet(cfg);
        // "auto" picked Cohere: when memory or disk is short right now, this video gets Parakeet instead of a stopped run
        if (speech == CohereModel.Files && AutoSpeech(cfg) && fromText is null && notEnglish is null
            && AutoFallback(FreeForCohere(FreeMemoryBytes(), Loaded.KeyOf("asr"), Models.DirOf(CohereModel.Files), Models.ParakeetDir), (item.RunTimeTicks ?? 0) / TimeSpan.TicksPerSecond * 16000, CohereDiskShortfall(Models, FreeBytes)) is { } why)
        {
            _log.LogInformation("Asubz: {Path}: using Parakeet for this video ({Why})", item.Path, why);
            speech = ModelStore.Parakeet;
        }
        // a video whose audio isn't English (nor a language transcribed) is only read for burned-in English subtitles
        var transcribing = fromText is null && (notEnglish is null || spoken is not null);
        var sets = transcribing ? new List<ModelStore.ModelSet> { speech } : new List<ModelStore.ModelSet>();
        // the transcript in another language becomes English first (unless only that language itself is wanted)
        var needEnglish = spoken is not null && (missing.Contains("en") || targets.Any(t => t != spoken.Code));
        if (needEnglish) sets.Add(spoken!.ToEnglish);
        sets.AddRange(targets.Where(t => t != spoken?.Code).Select(ModelStore.Translation));
        var dirs = new Dictionary<ModelStore.ModelSet, string>();
        if (fromText is null && notEnglish is null && speech == CohereModel.Files && CohereDiskShortfall(Models, FreeBytes) is { } shortfall)
            throw new EngineUnavailableException(shortfall);   // before downloading 910 MB that could not be used
        try
        {
            long total = sets.Sum(x => x.TotalBytes), before = 0;
            foreach (var set in sets)
            {
                if (!Models.IsReady(set)) _log.LogInformation("Asubz: downloading the {What} ({MB} MB), only needed once", set.What, set.TotalBytes / 1048576);
                var start = before;
                dirs[set] = set == ModelStore.Parakeet
                    ? await Models.EnsureParakeetAsync(new SyncProgress(p => progress?.Report(5 * (start + p * set.TotalBytes) / total)), ct).ConfigureAwait(false)
                    : await Models.EnsureAsync(set, new SyncProgress(p => progress?.Report(5 * (start + p * set.TotalBytes) / total)), ct).ConfigureAwait(false);
                before += set.TotalBytes;
            }
            if (fromText is null && notEnglish is null && speech == CohereModel.Files)
            {
                var dir = dirs[speech];
                try { await LowPriority.Run(() => { CohereModel.Prepare(dir, m => _log.LogInformation("Asubz: speech model: {What}", m), ct); return 0; }).ConfigureAwait(false); }
                catch (InvalidDataException)
                {
                    ModelStore.RemoveDamaged(dir, speech);   // a damaged download is fetched again on the next run
                    throw;
                }
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new EngineUnavailableException($"could not download a model: {e.Message}", e);
        }
        using var lease = Loaded.Use();   // models stay loaded until the batch has been idle for a while
        var threads = Threads(cfg);
        var asrShare = targets.Count == 0 ? 85.0 : 60.0;   // progress: 10..95, transcription then translation
        List<Cue> cues;
        // the foreign-language lines, as the release's forced English track has them
        var forced = new List<Cue>();
        if (spoken is null && (targets.Count > 0 || missing.Contains("en")) && EnglishText.PickForced(streams, item.Path, Generated) is { } ft
            && await EnglishReader(threads).ReadForcedAsync(item.Path, ft, ct, _yieldWhen).ConfigureAwait(false) is { Count: > 0 } forcedLines)
        {
            forced = forcedLines;
            _log.LogInformation("Asubz: {Path}: {Cues} line(s) of foreign dialogue from the forced English subtitles ({Which})", item.Path, forcedLines.Count, ft.Label);
        }
        var burned = new List<Cue>();
        List<Word> words = new(); List<(double A, double B)> heard = new(), sung = new();
        List<double> turns = new();
        List<(double A, double B)>? songs = null;   // the sung phrases the sound model confirmed; null: not checked
        // the shot changes are looked for while the speech is transcribed; stopped whenever they go unused
        await using var shots = hardsub is null && fromText is null && cfg.TimeToShotChanges && video is not null && !ShotChangeReader.TooBig(video.Width, video.Height)
            ? new ShotChangeReader.Background(stop => ShotChangeReader.ReadAsync(_encoder.EncoderPath, item.Path, stop, _yieldWhen), ct)
            : null;
        if (hardsub is null && fromText is null)
        {
            var voices = cfg.SpeakerDashes ? await SpeakerModelAsync(item, ct).ConfigureAwait(false) : null;
            var songModel = cfg.LeaveOutLyrics && !Musical(item) ? await SongModelAsync(item, ct).ConfigureAwait(false) : null;
            try { (words, heard, sung, turns, songs) = await TranscribeAsync(item, audio, dirs[speech], speech, threads, asrShare, setTmp, progress, ct, voices, spoken is not null, songModel).ConfigureAwait(false); }
            catch (NotEnglishException) when (cfg.ReadBurnedInSubtitles)
            {
                if (shots is not null) await shots.DisposeAsync().ConfigureAwait(false);   // the burned-in text needs no cuts
                hardsub = await HardsubAsync(item, video, threads, skip, ct).ConfigureAwait(false);
                if (hardsub is null) throw;
            }
            // audio tagged as another language that is English after all (a wrong tag, an English film from a Swedish
            // release): the transcript is English, so it is treated as English from here (run 125)
            if (spoken is not null && hardsub is null && LanguageCheck.EnglishShare(words) is { } share && share >= LanguageCheck.EnglishShareThreshold)
            {
                _log.LogWarning("Asubz: {Path}: the audio is tagged {Lang} but the speech is English ({Share:P0} common English words); treated as English",
                    item.Path, spoken.Name, share);
                spoken = null; needEnglish = false;
            }
        }
        if (hardsub is not null)
        {
            cues = hardsub; asrShare = 0; progress?.Report(10);
        }
        else if (fromText is not null)
        {
            cues = fromText; asrShare = 0; progress?.Report(10);
            burned = BurnedIn.Between(forced, cues);
            if (cfg.ReadBurnedInSubtitles && targets.Count > 0)
            {
                var speechSpans = await SpeechSpansAsync(item, audio, setTmp, ct).ConfigureAwait(false);
                burned.AddRange(await BurnedAsync(item, video, BurnedIn.Outside(BurnedIn.Uncovered(speechSpans, cues.Concat(burned).ToList()), skipCues), threads, ct).ConfigureAwait(false));
            }
        }
        else
        {
            var before = words.Count;
            var inSkip = words.Count(w => BurnedIn.Inside(w, skip));
            words = BurnedIn.OutsideOf(words, skip, credits, sung);
            if (words.Count < before || inSkip > 0)
                _log.LogInformation("Asubz: {Path}: {Words} words left out in the intro and credits ({Kept} kept as dialogue: scenes during or after the credits)",
                    item.Path, before - words.Count, inSkip - (before - words.Count));
            if (songs is { Count: > 0 })
            {
                var sungWords = words.Count;
                words = Lyrics.Without(words, songs);
                if (words.Count < sungWords)
                    _log.LogInformation("Asubz: {Path}: {Words} sung words left out ({Phrases} sung phrases)", item.Path, sungWords - words.Count, songs.Count);
                // a concert or music video that isn't tagged as music: nothing but songs. Skipped, not failed: an empty
                // file is never written, and a failure would have it transcribed again on every run (run 365)
                if (words.Count == 0 && forced.Count == 0) throw new SkipItemException("nothing but singing (song lyrics are left out; genre Musical or Music keeps them)");
            }
            if (spoken is null && cfg.FixCharacterNames && CastNames(item) is { Count: > 0 } cast)   // English words only
            {
                var fixedNames = Names.Fix(words, cast);
                var changed = fixedNames.Count(f => !words.Contains(f));
                if (changed > 0) _log.LogInformation("Asubz: {Path}: {Count} misheard character names fixed", item.Path, changed);
                words = fixedNames;
            }
            burned = forced.ToList();   // a copy: the burned-in lines added to it are not for the English file
            if (cfg.ReadBurnedInSubtitles && spoken is null)
                burned.AddRange(await BurnedAsync(item, video, BurnedIn.Outside(BurnedIn.Unsure(words).Concat(BurnedIn.Wordless(heard, words)),
                    forced.Concat(skipCues).Concat((songs ?? new()).Select(s => new Cue(s.A, s.B, ""))).ToList()), threads, ct).ConfigureAwait(false));   // not the songs left out
            if (burned.Count > 0)
            {
                // the speech model's guesses where the picture shows the translation are left out of the English
                var kept = BurnedIn.DropCovered(words, burned);
                burned = BurnedIn.NotHeard(burned, kept);
                words = kept;
                // the English file's forced lines: those not already heard as English (run 224: run 223 added them all,
                // twice where the speech model had the line too)
                forced = Kept(forced, burned);
            }
            cues = CueBuilder.Build(words);
            if (SpeakerTurns.Mark(cues, words, turns) is var dashed and > 0)
                _log.LogInformation("Asubz: {Path}: {Count} lines given speaker dashes", item.Path, dashed);
            if (cfg.TimeToShotChanges && video is not null)
            {
                if (ShotChangeReader.TooBig(video.Width, video.Height))
                    _log.LogInformation("Asubz: {Path}: shot changes not looked for ({W}×{H}: too slow to decode on the CPU)", item.Path, video.Width, video.Height);
                else if (shots is not null) cues = await ShotChangesAsync(item, cues, shots, ct).ConfigureAwait(false);
            }
        }
        // the lyrics of a text read (a foreign film's English subtitles, burned-in ones): its ♪ lines (run 364)
        if (cfg.LeaveOutLyrics && !Musical(item))
        {
            var unsung = Lyrics.WithoutMarked(cues);
            int Lines(List<Cue> cs) => cs.Sum(c => c.Text.Split('\n').Length);
            if (unsung.Count == 0 && cues.Count > 0) throw new SkipItemException("the subtitles are nothing but song lyrics, which are left out");
            if (Lines(unsung) < Lines(cues))
            {
                _log.LogInformation("Asubz: {Path}: {Lines} song lyric line(s) of the subtitles left out", item.Path, Lines(cues) - Lines(unsung));
                cues = unsung;
            }
            forced = Lyrics.WithoutMarked(forced); burned = Lyrics.WithoutMarked(burned);   // a forced track's and the picture's too
        }
        var srts = new Dictionary<string, string>();
        var native = cues;   // the transcript in the spoken language, when it isn't English
        if (needEnglish)
        {
            var started = DateTime.UtcNow;
            var toEn = spoken!.ToEnglish; var enDir = dirs[toEn];
            cues = await LowPriority.Run(() =>
            {
                var mt = Loaded.Get("mt-" + spoken.Code + "-en", $"{enDir}|{threads}", () => Load($"{spoken.Name}→English translation model", enDir, toEn, () => new OpusMt(enDir, threads)));
                return CueTranslator.Translate(native, texts => OpusMtTranslator.TranslateAll(mt, texts, TranslateBatch, ct));
            }).ConfigureAwait(false);
            _log.LogInformation("Asubz: {Path}: translated from {Lang} to English in {Sec:F0} s", item.Path, spoken.Name, (DateTime.UtcNow - started).TotalSeconds);
        }
        // burned-in lines are on screen in English already; a forced track's lines are not, and the foreign dialogue
        // has no English otherwise (run 223: they went into the translations only). The English file is the transcript,
        // or, for speech that can't be transcribed, the video's own English subtitles cleaned and timed (2 Jan 2027)
        if (missing.Contains("en")) srts["en"] = Srt.Write(EnglishFile(cues, hardsub is null && fromText is null ? forced : new List<Cue>()));
        if (burned.Count > 0) cues = BurnedIn.WithBurned(cues, burned);

        for (var t = 0; t < targets.Count; t++)
        {
            var lang = targets[t];
            if (lang == spoken?.Code) { srts[lang] = Srt.Write(native); continue; }   // the transcript itself, not translated twice
            var from = 10 + asrShare + (85 - asrShare) * t / targets.Count;
            var span = (85 - asrShare) / targets.Count;
            var started = DateTime.UtcNow;
            if (!dirs.TryGetValue(ModelStore.Translation(lang), out var mtDir))   // the tagged language, when the speech was English
                try { mtDir = dirs[ModelStore.Translation(lang)] = await Models.EnsureAsync(ModelStore.Translation(lang), null, ct).ConfigureAwait(false); }
                catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    throw new EngineUnavailableException($"could not download a model: {e.Message}", e);
                }
            var translated = await LowPriority.Run(() =>
            {
                var mt = Loaded.Get("mt-" + lang, $"{mtDir}|{threads}", () => Load($"{lang} translation model", mtDir, ModelStore.Translation(lang), () => new OpusMt(mtDir, threads, ModelStore.TranslationToken(lang))));
                return CueTranslator.Translate(cues, texts =>
                    OpusMtTranslator.TranslateAll(mt, texts, TranslateBatch, ct, new SyncProgress(p => progress?.Report(from + span * p))));
            }).ConfigureAwait(false);
            _log.LogInformation("Asubz: {Path}: translated to {Lang} in {Sec:F0} s", item.Path, lang, (DateTime.UtcNow - started).TotalSeconds);
            srts[lang] = Srt.Write(translated);
            if (t >= KeptTranslations) Loaded.Drop("mt-" + lang);   // run 126: ~450 MB each, loaded again in 0.5 s
        }
        var transcribed = hardsub is null && fromText is null;
        Quality.Set(item.Path, new QualityStore.Entry
        {
            Name = DisplayName(item), Source = hardsub is not null ? "burned-in" : fromText is not null ? "subtitles" : "transcribed",
            Model = transcribed ? (speech == ModelStore.ParakeetV3 ? $"parakeet-v3 ({spoken?.Code ?? "en"})" : speech == CohereModel.Files ? "cohere" : "parakeet") : null, Words = transcribed ? words.Count : 0,
            UnsureShare = transcribed ? QualityStore.UnsureShareOf(words) : null, BurnedLines = burned.Count, WhenUtc = DateTime.UtcNow,
        });
        return srts;
    }

    private static string DisplayName(BaseItem item) => item is MediaBrowser.Controller.Entities.TV.Episode e
        ? $"{e.SeriesName} S{e.ParentIndexNumber ?? 0:00}E{e.IndexNumber ?? 0:00} {e.Name}".Trim()
        : item.ProductionYear is { } y ? $"{item.Name} ({y})" : item.Name ?? Path.GetFileName(item.Path);

    /// <summary>Burned-in subtitle lines in <paramref name="spans"/> (<see cref="BurnedIn"/>). Never fails the video:
    /// without the text reader, or when the frames can't be read, the subtitles are made without those lines.</summary>
    private async Task<List<Cue>> BurnedAsync(BaseItem item, MediaStream? video, List<(double A, double B)> spans, int threads, CancellationToken ct)
    {
        var windows = BurnedIn.Merge(spans);
        if (windows.Count == 0) return new List<Cue>();
        try
        {
            var reader = await ScreenTextAsync(threads, ct).ConfigureAwait(false);
            var started = DateTime.UtcNow;
            var seen = await BurnedIn.ReadAsync(_encoder.EncoderPath, item.Path, video?.Width ?? 0, video?.Height ?? 0, windows, reader, ct, _yieldWhen).ConfigureAwait(false);
            var lines = BurnedIn.Lines(seen);
            _log.LogInformation("Asubz: {Path}: {Lines} burned-in subtitle lines in {Sec:F0} s of video where the speech isn't English (read in {Took:F0} s)",
                item.Path, lines.Count, windows.Sum(w => w.B - w.A), (DateTime.UtcNow - started).TotalSeconds);
            return lines;
        }
        catch (Exception e) when (e is not OperationCanceledException and not YieldException)
        {
            _log.LogInformation("Asubz: {Path}: could not read burned-in subtitles ({Error}); made without them", item.Path, e.Message);
            return new List<Cue>();
        }
    }

    /// <summary>A video with English subtitles burned in throughout (a foreign film with English hardsubs): 40 frames
    /// from 8 to 88 % of the way through are read, and when 15 % or more show a centred line of English, the whole video is
    /// read. Null when it isn't such a video, or what was read doesn't cover it like subtitles would.</summary>
    private async Task<List<Cue>?> HardsubAsync(BaseItem item, MediaStream? video, int threads, List<(double A, double B)> skip, CancellationToken ct)
    {
        if (item.RunTimeTicks is not > 0 || Local.NativeLoader.NativePath() is null) return null;
        var seconds = TimeSpan.FromTicks(item.RunTimeTicks.Value).TotalSeconds;
        try
        {
            var reader = await ScreenTextAsync(threads, ct).ConfigureAwait(false);
            var probe = BurnedIn.ProbeTimes(seconds).Select(t => (t, t + 0.4)).ToList();
            var seen = await BurnedIn.ReadAsync(_encoder.EncoderPath, item.Path, video?.Width ?? 0, video?.Height ?? 0, probe, reader, ct, _yieldWhen).ConfigureAwait(false);
            var hits = BurnedIn.HardsubHits(seen);
            if (hits < probe.Count * BurnedIn.HardsubMinShare)
            {
                _log.LogInformation("Asubz: {Path}: no English subtitles burned in ({Hits} of {Frames} frames)", item.Path, hits, probe.Count);
                return null;
            }
            var started = DateTime.UtcNow;
            var all = BurnedIn.Merge(new[] { (0.0, seconds) }, pad: 0, max: seconds + 1);
            var lines = BurnedIn.Lines(await BurnedIn.ReadAsync(_encoder.EncoderPath, item.Path, video?.Width ?? 0, video?.Height ?? 0, all, reader, ct, _yieldWhen).ConfigureAwait(false));
            lines = lines.Where(l => !skip.Any(s => s.A < l.End && l.Start < s.B)).ToList();   // rolling credits
            if (EnglishText.Unusable(lines, item.RunTimeTicks) is { } why)
            {
                _log.LogInformation("Asubz: {Path}: the burned-in subtitles read are not usable ({Why})", item.Path, why);
                return null;
            }
            _log.LogInformation("Asubz: {Path}: {Lines} lines of English subtitles burned into the picture, read in {Min:F0} min", item.Path, lines.Count, (DateTime.UtcNow - started).TotalMinutes);
            return lines;
        }
        catch (Exception e) when (e is not OperationCanceledException and not YieldException)
        {
            _log.LogInformation("Asubz: {Path}: could not look for burned-in subtitles ({Error})", item.Path, e.Message);
            return null;
        }
    }

    /// <summary>The on-screen text reader (downloaded the first time, kept loaded like the other models).</summary>
    private async Task<ScreenText> ScreenTextAsync(int threads, CancellationToken ct)
    {
        if (!Models.IsReady(ModelStore.ScreenText))
            _log.LogInformation("Asubz: downloading the {What} ({MB} MB), only needed once", ModelStore.ScreenText.What, ModelStore.ScreenText.TotalBytes / 1048576);
        var dir = await Models.EnsureAsync(ModelStore.ScreenText, null, ct).ConfigureAwait(false);
        // made on the low-priority worker (run 133): on Linux ONNX's pool threads take the creating thread's priority, and
        // this one was made on a thread-pool thread, so its threads ran at normal priority for as long as it stayed loaded
        return await LowPriority.Run(() => Loaded.Get("ocr", $"{dir}|{threads}", () => Load("on-screen text reader", dir, ModelStore.ScreenText, () => new ScreenText(dir, threads)))).ConfigureAwait(false);
    }

    /// <summary>Reads a video's own subtitles; image subtitles with the on-screen text reader.</summary>
    private EnglishText.Reader EnglishReader(int threads) => new(_encoder.EncoderPath, TempFolder) { Ocr = c => ScreenTextAsync(threads, c) };

    /// <summary>Speech in the whole audio track (VAD spans, seconds), for <see cref="BurnedIn.Uncovered"/>. Empty when the
    /// audio can't be read: the translations are then made without burned-in lines.</summary>
    private async Task<List<(double A, double B)>> SpeechSpansAsync(BaseItem item, AudioCandidate audio, Action<string> setTmp, CancellationToken ct)
    {
        if (Local.NativeLoader.NativePath() is null || TempShortfall(FreeBytes(TempFolder), item.RunTimeTicks, 1) is not null) return new();
        var wav = Path.Combine(TempFolder, $"asubz-{Guid.NewGuid():N}.wav");
        setTmp(wav);
        try
        {
            await new AudioExtractor(_encoder.EncoderPath, _log).ExtractAsync(item.Path, audio.Index, Math.Min(2, audio.Channels), wav, ct, _yieldWhen).ConfigureAwait(false);
            var pcm = Wav.ReadMono16k(wav);
            TryDelete(wav);
            return await LowPriority.Run(() =>
            {
                using var vad = new SileroVad(Assets.Read("silero_vad_v6.onnx"));
                var probs = vad.Probabilities(pcm, ct);
                return LocalTranscriber.Speech(probs, pcm.Length);
            }).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException and not YieldException)
        {
            _log.LogInformation("Asubz: {Path}: could not find the speech for burned-in subtitles ({Error})", item.Path, e.Message);
            TryDelete(wav);
            return new();
        }
    }

    /// <summary>English words from the audio (built-in engine). Throws <see cref="SkipItemException"/> when there is no
    /// speech or it isn't English.</summary>
    /// <summary>The voice model's file, downloaded the first time; null when it can't be had (the subtitles are made
    /// without dashes then, not held up).</summary>
    /// <summary>A musical keeps its songs: its genres (or its series') say Musical or Music.</summary>
    public static bool Musical(BaseItem item)
    {
        static bool Sings(IEnumerable<string>? genres) => genres?.Any(g => g.Trim().Equals("Musical", StringComparison.OrdinalIgnoreCase)
            || g.Trim().Equals("Music", StringComparison.OrdinalIgnoreCase)) == true;
        return Sings(item.Genres) || (item is MediaBrowser.Controller.Entities.TV.Episode { Series: { } s } && Sings(s.Genres));
    }

    private async Task<string?> SongModelAsync(BaseItem item, CancellationToken ct)
    {
        try
        {
            if (!Models.IsReady(ModelStore.Songs))
                _log.LogInformation("Asubz: downloading the {What} ({MB} MB), only needed once", ModelStore.Songs.What, Math.Max(1, ModelStore.Songs.TotalBytes / 1048576));
            var dir = await Models.EnsureAsync(ModelStore.Songs, null, ct).ConfigureAwait(false);
            return Path.Combine(dir, ModelStore.Songs.Files[0].Name);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogWarning("Asubz: {Path}: song lyrics kept: could not download the {What} ({Error})", item.Path, ModelStore.Songs.What, e.Message);
            return null;
        }
    }

    private async Task<string?> SpeakerModelAsync(BaseItem item, CancellationToken ct)
    {
        try
        {
            if (!Models.IsReady(ModelStore.Speaker))
                _log.LogInformation("Asubz: downloading the {What} ({MB} MB), only needed once", ModelStore.Speaker.What, ModelStore.Speaker.TotalBytes / 1048576);
            var dir = await Models.EnsureAsync(ModelStore.Speaker, null, ct).ConfigureAwait(false);
            return Path.Combine(dir, ModelStore.Speaker.Files[0].Name);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _log.LogWarning("Asubz: {Path}: no speaker dashes: could not download the {What} ({Error})", item.Path, ModelStore.Speaker.What, e.Message);
            return null;
        }
    }

    private async Task<(List<Word> Words, List<(double A, double B)> Speech, List<(double A, double B)> Sung, List<double> Turns, List<(double A, double B)>? Songs)> TranscribeAsync(BaseItem item, AudioCandidate audio, string modelDir, ModelStore.ModelSet speech, int threads, double asrShare,
        Action<string> setTmp, IProgress<double>? progress, CancellationToken ct, string? voices = null, bool otherLanguage = false, string? songModel = null)
    {
        if (!otherLanguage && ForeignSeries(item, audio) is { } likeTheRest) throw new NotEnglishException(likeTheRest);
        if (TempShortfall(FreeBytes(TempFolder), item.RunTimeTicks, audio.Channels > 2 ? 2 : 1) is { } full) throw new EngineUnavailableException(full);
        var wav = Path.Combine(TempFolder, $"asubz-{Guid.NewGuid():N}.wav");
        setTmp(wav);
        _log.LogInformation("Asubz: {Path}: extracting audio stream {Idx} ({Ch} ch)", item.Path, audio.Index, audio.Channels);
        await new AudioExtractor(_encoder.EncoderPath, _log).ExtractAsync(item.Path, audio.Index, audio.Channels, wav, ct, _yieldWhen).ConfigureAwait(false);
        var pcm = Wav.ReadDialogue16k(wav, out var source);
        TryDelete(wav);   // a moment's hold on it must not fail the item
        if (audio.Channels > 2) _log.LogInformation("Asubz: {Path}: speech from the {Source}", item.Path, source);
        if (Incomplete(pcm.Length / 16000.0, item.RunTimeTicks) is { } cut) throw new IncompleteFileException(cut);
        progress?.Report(10);

        var asrKey = $"{modelDir}|{threads}";
        // a small server (2 GB Raspberry Pi, a tight container limit) could have Jellyfin itself killed for lack of memory;
        // with the model already loaded, only the audio is new
        if (!Loaded.Has("asr", asrKey))
        {
            Loaded.DropOther("asr", asrKey);   // a model switched in the settings: the old one's memory is about to be free
            GC.Collect();
            var cohere = speech == CohereModel.Files;
            if (FreeMemoryBytes() is { } free && MemoryShort(free, pcm.Length, cohere) is { } shortExc) throw shortExc;
        }

        var started = DateTime.UtcNow;
        // below normal priority (Local.LowPriority): playback and transcoding come first
        var (words, confidence, foreign, tokens, nonLatin, heard, turns, songs) = await LowPriority.Run(() =>
        {
            LocalTranscriber tr;
            try { tr = Loaded.Get("asr", asrKey, () => Load("speech model", modelDir, speech, () => new LocalTranscriber(modelDir, threads))); }
            catch (Exception e) when (e is DllNotFoundException or TypeInitializationException or EntryPointNotFoundException or BadImageFormatException)
            {
                throw new EngineUnavailableException($"the built-in speech engine cannot run on this platform ({Local.NativeLoader.Rid()}): {e.Message}", e);
            }
            // the cast's names steer the decoding toward them ("Reed" heard as "Breath", 2 Jan 2027): English speech, with
            // "Fix character names" on; set for every video, so one video's names never carry over to the next
            var steer = !otherLanguage && Plugin.Instance?.Configuration is { FixCharacterNames: true } ? Names.ForBoost(CastRoles(item)) : new();
            if (tr.SetNames(steer) is var steered and > 0)
                _log.LogInformation("Asubz: {Path}: listening for {Count} character names", item.Path, steered);
            // untagged audio: a few minutes first, and a clear "not English" stops there. Run 229: 600+ untagged Japanese
            // episodes (Naruto) on the server, each transcribed whole (~2 min) before the same check skipped it
            // (Cohere only: it writes such speech in its own script; Parakeet writes Latin letters whatever it hears)
            // (run 234: not again for a series one of whose episodes has already turned out English: the sample costs
            // about 7 % of an episode, for nothing on an English series)
            var probe = !otherLanguage && speech == CohereModel.Files && StreamPicker.LanguageUnknown(audio);
            var series = SeriesOf(item);
            if (probe && !(series is { } known && _englishSeries.ContainsKey(known)) && ProbeSlice(pcm) is { } sample
                && ProbeSaysForeign(tr.TranscribeWords(sample, null, ct)) is { } early)
            {
                NoteForeignEpisode(item);
                throw new NotEnglishException(early);
            }
            var made = tr.TranscribeWords(pcm, new SyncProgress(p => progress?.Report(10 + asrShare * p)), ct);
            if (probe && series is { } s && LanguageCheck.NonLatinShare(made) is < LanguageCheck.NonLatinThreshold) _englishSeries[s] = 0;
            // speaker changes inside cues, while the audio is still here (run 118); a broken voice model costs the dashes only
            var changes = new List<double>();
            if (voices is not null)
                try
                {
                    // through Load (run 131): its ONNX threads below normal on Windows too, and a damaged file is removed
                    // so it is fetched again (a failure here costs the dashes only: caught below)
                    var spk = Loaded.Get("speaker", $"{voices}|{threads}", () => Load(ModelStore.Speaker.What, Path.GetDirectoryName(voices)!, ModelStore.Speaker, () => new SpeakerTurns(voices, threads)));
                    changes = spk.Changes(CueBuilder.Build(made), made, pcm, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log.LogWarning("Asubz: {Path}: no speaker dashes ({Error})", item.Path, e.Message);
                }
            // the sung phrases the sound model hears as singing, while the audio is here (run 363); a broken sound model
            // leaves every line in
            List<(double A, double B)>? confirmed = null;
            if (songModel is not null && tr.LastSungPhrases.Count > 0)
                try
                {
                    var check = Loaded.Get("songs", $"{songModel}|{threads}", () => Load(ModelStore.Songs.What, Path.GetDirectoryName(songModel)!, ModelStore.Songs, () => new SongCheck(songModel, threads)));
                    confirmed = check.Confirm(tr.LastSungPhrases, pcm, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log.LogWarning("Asubz: {Path}: song lyrics kept ({Error})", item.Path, e.Message);
                }
            return (made, tr.LastConfidence, tr.LastForeignScore, tr.LastTokenCount, tr.LastNonLatin, (tr.LastSpeech, tr.LastSung), changes, confirmed);
        }).ConfigureAwait(false);
        var cues = CueBuilder.Build(words);
        _log.LogInformation("Asubz: {Path}: {Cues} English cues in {Sec:F0} s ({Threads} threads, confidence {Conf}, foreign score {Foreign})", item.Path, cues.Count,
            (DateTime.UtcNow - started).TotalSeconds, threads, confidence is { } c ? c.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) : "-",
            foreign is { } f ? f.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : "-");

        if (cues.Count == 0) throw new SkipItemException("no speech found");
        if (!otherLanguage && LanguageCheck.NotEnglish(foreign, confidence, tokens, nonLatin) is { } why)
        {
            if (StreamPicker.LanguageUnknown(audio)) NoteForeignEpisode(item);
            throw new NotEnglishException(why);
        }
        if (!otherLanguage && StreamPicker.LanguageUnknown(audio) && SeriesOf(item) is { } heardEnglish) _englishSeries[heardEnglish] = 0;
        // the songs over the credits: the confirmed ones when the sound model ran
        return (words, heard.LastSpeech, songs ?? heard.LastSung, turns, songs);
    }

    /// <summary>Why a video looks only partly downloaded, or null. ffmpeg reads such a file to where it ends ("File ended
    /// prematurely") and exits fine; seen on the server: a Naruto episode of 23:36 with 54 s of audio became a
    /// two-line subtitle. The skip is undone when the file changes (a full download replaces it).</summary>
    public static string? Incomplete(double audioSeconds, long? runTimeTicks)
    {
        if (runTimeTicks is not > 0) return null;
        var video = TimeSpan.FromTicks(runTimeTicks.Value).TotalSeconds;
        if (audioSeconds >= video * 0.5 || video - audioSeconds < 120) return null;   // short gaps, trailing silence: fine
        return $"the file looks incomplete: {TimeSpan.FromSeconds(audioSeconds):m\\:ss} of audio in a {TimeSpan.FromSeconds(video):h\\:mm\\:ss} video";
    }

    /// <summary>Loads a model with its ONNX threads below normal priority, and logs how long that took. A model that won't
    /// load stops the run instead of counting as a failure of every video (three runs of that marked the whole library as
    /// failed): damaged files (checked against their SHA-256) are removed so the next run downloads them again; intact
    /// ones are kept, so a different cause doesn't mean a fresh download every run (run 48).</summary>
    /// <summary>An error that says the model's files won't load. A damaged vocab.json or config.json (the translation
    /// models, Cohere) throws a JSON error: that wasn't one, and it failed each video instead of stopping the run (run 332).</summary>
    public static bool ModelLoadFailed(Exception e) =>
        e is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or InvalidDataException or FormatException or System.Text.Json.JsonException
            or KeyNotFoundException;

    private T Load<T>(string what, string dir, ModelStore.ModelSet set, Func<T> create)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        T made;
        try { made = LowPriority.CreateLowered(create); }
        catch (Exception e) when (ModelLoadFailed(e))
        {
            var damaged = ModelStore.RemoveDamaged(dir, set);
            if (set == CohereModel.Files) damaged.AddRange(CohereModel.RemoveDamagedBuilt(dir));
            throw new EngineUnavailableException(damaged.Count > 0
                ? $"the {what} could not be loaded: {string.Join(", ", damaged)} damaged and removed; replaced on the next run"
                : $"the {what} could not be loaded ({e.Message}); its files are intact", e);
        }
        _log.LogInformation("Asubz: loaded the {What} in {Sec:F1} s (kept until 2 minutes without work)", what, sw.Elapsed.TotalSeconds);
        return made;
    }

    /// <summary>Submits the job for the <paramref name="missing"/> languages (English is always made); when the engine
    /// refuses newer languages they are dropped from <paramref name="missing"/> and the job is sent again with the rest,
    /// or the video waits when nothing else is missing (run 124).</summary>
    private async Task<string> SubmitKnownAsync(EngineClient engine, BaseItem item, string file, List<string> missing, CancellationToken ct)
    {
        try { return await engine.SubmitAsync(file, missing.Where(l => l != "en"), ct).ConfigureAwait(false); }
        catch (EngineTargetsRefusedException e)
        {
            _log.LogWarning("Asubz: {Reason}", e.Message);
            missing.RemoveAll(l => e.Refused.Contains(l, StringComparer.OrdinalIgnoreCase));
            if (missing.Count == 0) throw new ItemNotReadyException(e.Message);
            return await engine.SubmitAsync(file, missing.Where(l => l != "en"), ct).ConfigureAwait(false);
        }
    }

    private async Task<Dictionary<string, string>> RemoteAsync(BaseItem item, AudioCandidate audio, EngineClient engine, PluginConfiguration cfg,
        List<string> missing, Action<string> setTmp, IProgress<double>? progress, CancellationToken ct)
    {
        // always the audio: the GPU engine transcribes every language, so the set is made from its own English
        if (TempShortfall(FreeBytes(TempFolder), item.RunTimeTicks, 1) is { } full) throw new EngineUnavailableException(full);
        var flac = Path.Combine(TempFolder, $"asubz-{Guid.NewGuid():N}.flac");
        setTmp(flac);
        _log.LogInformation("Asubz: {Path}: extracting audio stream {Idx} ({Ch} ch)", item.Path, audio.Index, audio.Channels);
        await new AudioExtractor(_encoder.EncoderPath, _log).ExtractAsync(item.Path, audio.Index, audio.Channels, flac, ct, _yieldWhen).ConfigureAwait(false);
        if (Flac.Seconds(flac) is { } sec && Incomplete(sec, item.RunTimeTicks) is { } cut) throw new IncompleteFileException(cut);
        progress?.Report(5);

        // The engine always produces English first; sv/es are translated from it.
        var id = await SubmitKnownAsync(engine, item, flac, missing, ct).ConfigureAwait(false);
        TryDelete(flac);
        var st = await engine.WaitAsync(id, TimeSpan.FromMinutes(Math.Max(5, cfg.JobTimeoutMinutes)),
            s => progress?.Report(5 + 90 * s.Progress), ct).ConfigureAwait(false);
        _log.LogInformation("Asubz: {Path}: engine finished (spoken language {Lang})", item.Path, st.Language);

        var srts = new Dictionary<string, string>();
        try
        {
            foreach (var lang in missing) srts[lang] = await engine.GetSrtAsync(id, lang, ct).ConfigureAwait(false);
        }
        finally { await engine.DeleteAsync(id).ConfigureAwait(false); }   // also when fetching a result fails
        return srts;
    }
}
