namespace Asubz.Plugin.Local;

/// <summary>Cue-aware translation (port of engine/asubz_engine/translate.py, keep the two in step): cues are grouped
/// into sentence units so a sentence split over two cues is translated whole, then the translated words are spread
/// back over the original cues by length. Timing never changes; empty parts merge into the previous cue.</summary>
public static class CueTranslator
{
    private static readonly string[] End = { ".", "?", "!", "…", "\"", "”" };

    public static List<List<int>> Units(IReadOnlyList<Cue> cues)
    {
        var units = new List<List<int>>();
        var cur = new List<int>();
        for (var i = 0; i < cues.Count; i++)
        {
            cur.Add(i);
            var flat = cues[i].Text.Replace('\n', ' ').TrimEnd();
            var gap = i + 1 < cues.Count ? cues[i + 1].Start - cues[i].End : 99;
            if (End.Any(e => flat.EndsWith(e, StringComparison.Ordinal)) || gap > 1.5 || cur.Count >= 4)
            {
                units.Add(cur); cur = new List<int>();
            }
        }
        if (cur.Count > 0) units.Add(cur);
        return units;
    }

    public static List<string> Split(string text, IReadOnlyList<int> weights)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int k = weights.Count, n = words.Length;
        if (k == 1) return new List<string> { text };
        if (n <= k)
        {
            var o = words.Take(k - 1).ToList();
            o.Add(string.Join(' ', words.Skip(k - 1)));
            while (o.Count < k) o.Add("");
            return o.Take(k).ToList();
        }
        var total = (double)weights.Sum();
        var parts = new List<string>();
        int pos = 0, acc = 0;
        for (var j = 0; j < k - 1; j++)
        {
            acc += weights[j];
            var end = Math.Max(pos + 1, Math.Min((int)Math.Round(n * acc / total, MidpointRounding.ToEven), n - (k - 1 - j)));
            parts.Add(string.Join(' ', words[pos..end])); pos = end;
        }
        parts.Add(string.Join(' ', words[pos..]));
        return parts;
    }

    public static List<Cue> MergeEmpty(IEnumerable<Cue> cues)
    {
        var res = new List<Cue>();
        foreach (var c in cues)
        {
            if (c.Text.Trim().Length > 0) res.Add(c);
            else if (res.Count > 0 && c.Start - res[^1].End < 1.0) res[^1].End = c.End;
        }
        return res;
    }

    /// <param name="translate">Translates a list of texts, keeping their order.</param>
    public static List<Cue> Translate(IReadOnlyList<Cue> cues, Func<IReadOnlyList<string>, string[]> translate)
    {
        var units = Units(cues);
        var texts = units.Select(u => string.Join(' ', u.Select(i => cues[i].Text.Replace('\n', ' ')))).ToList();
        var hyp = translate(texts);
        var outp = cues.Select(c => new Cue(c.Start, c.End, c.Text)).ToList();
        for (var j = 0; j < units.Count; j++)
        {
            var u = units[j];
            var parts = Split(hyp[j], u.Select(i => cues[i].Text.Length).ToList());
            for (var p = 0; p < u.Count; p++)
                outp[u[p]] = new Cue(cues[u[p]].Start, cues[u[p]].End, CueBuilder.Wrap(parts[p]));
        }
        return MergeEmpty(outp);
    }
}
