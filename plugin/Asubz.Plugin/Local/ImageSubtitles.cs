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
        return res;
    }
}
