using Asubz.Plugin.Local;

namespace Asubz.Plugin.Services;

/// <summary>Looks over the subtitle files Asubz made (its own, unchanged since it wrote them) for ones that making them
/// again would improve: damaged files, and files from versions before a fix that changes their content. Content that
/// today's version writes too (a fast line, a real "no, no, no") is not flagged: remaking it would give the same.
/// Run 83, at the user's suggestion: 625 of the library's 1,198 Asubz files predate 0.5.8.0.</summary>
public static class SubtitleCheck
{
    /// <summary>0.5.8.0 (21 Dec 2026, 09:22 CET) added the guards against invented translations (an EU regulation for
    /// "As-salamu alaykum", loops, made-up second sentences); files written before it have none of them.</summary>
    public static readonly DateTime GuardsSinceUtc = new(2026, 12, 21, 8, 22, 22, DateTimeKind.Utc);

    public sealed record Finding(string Subtitle, string Media, string Lang, string Reason);

    /// <summary>Why the file should be made again, or null when it is fine.</summary>
    public static string? Problem(GeneratedStore.Entry e, string text)
    {
        var cues = Srt.Read(text, sort: false);
        if (cues.Count == 0) return "it has no subtitle lines";
        for (var i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            if (c.End <= c.Start) return $"a line ends before it starts ({Srt.Timestamp(c.Start)})";
            if (i > 0 && c.Start < cues[i - 1].Start) return $"lines are out of order ({Srt.Timestamp(c.Start)})";
            // overlapping lines are not damage: they come from the English subtitles or a burned-in sign during the
            // dialogue, and a remake writes them the same, so each check removed and remade the file again (run 172)
        }
        if (e.WrittenUtc < GuardsSinceUtc) return "made before 0.5.8.0, which added the guards against invented translations";
        return null;
    }

    /// <summary>Translations (all but English) that were made from the video's own English subtitles, for a video whose
    /// speech Asubz transcribes: made again, the whole set comes from Asubz's own English, so every Asubz file of a
    /// video says the same (the user's choice, 2 Jan 2027). Videos whose speech can't be transcribed keep theirs: made
    /// again they would come from the same subtitles.</summary>
    public static List<Finding> TranslatedFromVideoSubtitles(GeneratedStore store, QualityStore quality, Func<string, bool> speechUsable,
        CancellationToken ct = default)
    {
        var res = new List<Finding>();
        var lines = quality.Snapshot();
        var usable = new Dictionary<string, bool>(PathCompare.Comparer);
        foreach (var (sub, e) in store.Snapshot())
        {
            ct.ThrowIfCancellationRequested();
            if (e.Lang == "en") continue;
            if (!lines.TryGetValue(e.Media, out var q) || q.Source != "subtitles") continue;
            if (store.Check(sub) != GeneratedStore.State.Current) continue;
            if (!usable.TryGetValue(e.Media, out var ok)) usable[e.Media] = ok = speechUsable(e.Media);
            if (ok) res.Add(new Finding(sub, e.Media, e.Lang, "translated from the video's own English subtitles; made again, it comes from Asubz's own English"));
        }
        return res;
    }

    /// <summary>Whether the Generate task would make a removed file again: a file it would skip (a language switched off,
    /// a library unticked, a video on the skip list or gone) must not be removed, or it would be lost for good.</summary>
    public static bool WouldBeRemade(string lang, Configuration.PluginConfiguration cfg, bool candidate, bool included, bool skipped) =>
        candidate && included && !skipped && SubtitleGenerator.MakeableLanguages(cfg).Contains(lang);

    /// <summary>The findings whose files the Generate task would make again (see <see cref="WouldBeRemade"/>).</summary>
    public static List<Finding> Remakeable(IEnumerable<Finding> found, Configuration.PluginConfiguration cfg,
        MediaBrowser.Controller.Library.ILibraryManager library, SubtitleGenerator generator)
    {
        var res = new List<Finding>();
        foreach (var f in found)
        {
            // a video Jellyfin can't look up is kept as it is: the lookup that threw broke the whole check (run 328)
            MediaBrowser.Controller.Entities.BaseItem? item;
            try { item = library.FindByPath(f.Media, false); }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException) { item = null; }
            var candidate = item is not null && SubtitleGenerator.IsCandidate(item);
            if (WouldBeRemade(f.Lang, cfg, candidate, candidate && Libraries.Included(item!, library, cfg.ExcludedLibraries),
                    generator.Failures.ShouldSkip(f.Media, cfg.UseRemoteEngine, cfg.TranscribeOtherLanguages)))
                res.Add(f);
        }
        return res;
    }

    /// <summary>Every Asubz file that would be made again, with the reason. Files edited or deleted by someone, or made
    /// for an earlier version of the video, are left out (those have their own handling).</summary>
    public static List<Finding> Review(GeneratedStore store, CancellationToken ct = default)
    {
        var res = new List<Finding>();
        foreach (var (sub, e) in store.Snapshot())
        {
            ct.ThrowIfCancellationRequested();
            if (store.Check(sub) != GeneratedStore.State.Current) continue;
            string text;
            try { text = File.ReadAllText(sub); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { continue; }
            if (Problem(e, text) is { } why) res.Add(new Finding(sub, e.Media, e.Lang, why));
        }
        return res;
    }
}
