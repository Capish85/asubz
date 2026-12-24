namespace Asubz.Plugin.Local;

/// <summary>Cue ends moved onto nearby shot changes, as subtitlers time them: a subtitle that ends a moment after a cut
/// flickers across it.</summary>
public static class ShotChanges
{
    /// <summary>How far an end moves back to a cut (s).</summary>
    public const double Near = 0.5;

    /// <summary>How far an end is held on to the next cut (s).</summary>
    public const double Hold = 0.6;

    /// <summary>An end with a cut less than <see cref="Near"/> before it moves to the cut, or is held on to a cut less than
    /// <paramref name="hold"/> after it. A cue never gets shorter than <see cref="CueBuilder.MinDur"/> and never runs into
    /// the next one. Starts stay with the speech: the official subtitles start on a cut 3 times in 68 cues, and starts
    /// moved onto cuts gave 14. Run 109, 10 minutes of Dune: Part Two: ends on a cut 3 of 66 → 15 (official: 16 of 68).</summary>
    public static List<Cue> Snap(IReadOnlyList<Cue> cues, IReadOnlyList<double> cuts, double hold = Hold)
    {
        var sorted = cuts.OrderBy(c => c).ToArray();
        var res = cues.Select(c => new Cue(c.Start, c.End, c.Text)).ToList();
        double? First(double from, double to)
        {
            var i = Array.BinarySearch(sorted, from);
            if (i < 0) i = ~i;
            return i < sorted.Length && sorted[i] < to ? sorted[i] : null;
        }
        double? Last(double from, double to)
        {
            var i = Array.BinarySearch(sorted, to);
            if (i < 0) i = ~i;
            i--;
            return i >= 0 && sorted[i] > from ? sorted[i] : null;
        }
        for (var n = 0; n < res.Count; n++)
        {
            var c = res[n];
            var nextStart = n + 1 < res.Count ? res[n + 1].Start : double.PositiveInfinity;
            // never faster to read than CueBuilder allows, never longer than its longest cue
            var chars = c.Text.Replace("\n", "").Length;
            if (Last(Math.Max(c.End - Near, c.Start), c.End - 1e-6) is { } e && e - c.Start >= CueBuilder.MinDur && chars / (e - c.Start) <= CueBuilder.MaxCps) c.End = e;
            else if (First(c.End + 1e-6, c.End + hold) is { } later && later < nextStart - CueBuilder.Gap && later - c.Start <= CueBuilder.MaxDur) c.End = later;
        }
        return res;
    }
}
