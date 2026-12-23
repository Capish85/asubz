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
        var cues = Srt.Read(text);
        if (cues.Count == 0) return "it has no subtitle lines";
        for (var i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            if (c.End <= c.Start) return $"a line ends before it starts ({Srt.Timestamp(c.Start)})";
            if (i > 0 && c.Start < cues[i - 1].Start) return $"lines are out of order ({Srt.Timestamp(c.Start)})";
            if (i > 0 && c.Start < cues[i - 1].End - 0.05) return $"lines overlap ({Srt.Timestamp(c.Start)})";
        }
        if (e.WrittenUtc < GuardsSinceUtc) return "made before 0.5.8.0, which added the guards against invented translations";
        return null;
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
