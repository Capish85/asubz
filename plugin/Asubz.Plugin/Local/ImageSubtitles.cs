namespace Asubz.Plugin.Local;

/// <summary>Image subtitles (PGS) to text cues: each picture read with <see cref="ScreenText"/>, its rows one line each.</summary>
public static class ImageSubtitles
{
    /// <summary>Rows read with less confidence are left out (a picture with nothing readable gives no cue).</summary>
    public const double MinConfidence = 0.75;

    public static List<Cue> Read(IReadOnlyList<Pgs.Picture> pictures, ScreenText reader, CancellationToken ct, IProgress<double>? progress = null)
    {
        var res = new List<Cue>();
        for (var i = 0; i < pictures.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var p = pictures[i];
            var (bgr, w, h) = Pgs.ForReading(p);
            var rows = reader.Read(bgr, w, h).Where(l => l.Confidence >= MinConfidence).Select(l => l.Text).ToList();
            if (rows.Count > 0 && p.End > p.Start) res.Add(new Cue(p.Start, p.End, string.Join('\n', rows)));
            if (i % 50 == 0) progress?.Report(i / (double)pictures.Count);
        }
        return Merge(res);
    }

    /// <summary>The same text shown in pictures one after another is one cue: a fade in or out is a picture per step
    /// (a new palette each), and each step read alone gave the line several times, some a frame long, which the
    /// translations' reading-time step then stretched over each other (run 232).</summary>
    public const double JoinGap = 0.1;

    public static List<Cue> Merge(List<Cue> cues)
    {
        var res = new List<Cue>(cues.Count);
        foreach (var c in cues)
            if (res.Count > 0 && res[^1].Text == c.Text && c.Start - res[^1].End < JoinGap && c.Start >= res[^1].Start)
                res[^1].End = Math.Max(res[^1].End, c.End);
            else res.Add(c);
        return res;
    }
}
