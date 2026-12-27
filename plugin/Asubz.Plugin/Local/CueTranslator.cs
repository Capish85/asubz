namespace Asubz.Plugin.Local;

/// <summary>A cue shown wholly in italics (narration, a voice off screen, a phone call), marked "&lt;i&gt;…&lt;/i&gt;" by
/// <see cref="Services.EnglishText.Reader"/>: the tags stay out of the translation, which is set in italics again (run 169).</summary>
/// <summary>A cue shown at the top of the picture ("{\an8}", so it doesn't cover a caption or on-screen text), marked
/// by <see cref="Services.EnglishText.Reader"/>: the tag stays out of the translation, which goes to the top again (run 174).</summary>
public static class Placement
{
    public const string Top = "{\\an8}";

    public static bool IsTop(string text) => text.TrimStart().StartsWith(Top, StringComparison.Ordinal);

    public static string Strip(string text) => IsTop(text) ? text.TrimStart()[Top.Length..].TrimStart() : text;

    /// <summary>The text without placement or italic marks, for an engine that doesn't know them.</summary>
    public static string Plain(string text) => Italics.Strip(Strip(text));
}

public static class Italics
{
    public static bool IsWhole(string text)
    {
        var t = text.Trim();
        return t.Length > 7 && t.StartsWith("<i>", StringComparison.Ordinal) && t.EndsWith("</i>", StringComparison.Ordinal)
               && t.IndexOf("<i>", 3, StringComparison.Ordinal) < 0;
    }

    public static string Strip(string text) => IsWhole(text) ? text.Trim()[3..^4].Trim() : text;

    public static string Wrap(string text) => $"<i>{text}</i>";
}

/// <summary>Cue-aware translation (port of engine/asubz_engine/translate.py, keep the two in step): cues are grouped
/// into sentence units so a sentence split over two cues is translated whole, then the translated words are spread
/// back over the original cues by length. Timing never changes; empty parts merge into the previous cue.</summary>
public static class CueTranslator
{
    private static readonly string[] End = { ".", "?", "!", "…", "\"", "”" };

    /// <summary>A sentence carried over to the next line: "I was going to..." / "...the store", or a next line that
    /// starts in lower case. One unit then, not two halves each translated alone (run 177: about 70 of 4,400 .bench lines;
    /// "de goda, gammaldags värderingarna" where the halves lost "goda").</summary>
    public static bool Continues(IReadOnlyList<Cue> cues, int i)
    {
        if (i + 1 >= cues.Count) return false;
        var a = cues[i].Text.Replace('\n', ' ').TrimEnd();
        var b = cues[i + 1].Text.TrimStart();
        if (!(a.EndsWith("...", StringComparison.Ordinal) || a.EndsWith('…'))) return false;
        return b.StartsWith("...", StringComparison.Ordinal) || b.StartsWith('…') || (b.Length > 0 && char.IsLower(b[0]));
    }

    public static List<List<int>> Units(IReadOnlyList<Cue> cues)
    {
        var units = new List<List<int>>();
        var cur = new List<int>();
        for (var i = 0; i < cues.Count; i++)
        {
            cur.Add(i);
            var flat = cues[i].Text.Replace('\n', ' ').TrimEnd();
            var gap = i + 1 < cues.Count ? cues[i + 1].Start - cues[i].End : 99;
            if ((End.Any(e => flat.EndsWith(e, StringComparison.Ordinal)) && !Continues(cues, i)) || gap > 1.5 || cur.Count >= 4)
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
        if (Balanced(words, weights) is { } best) return best;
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

    /// <summary>Cuts the translated words into weights.Count non-empty parts whose lengths follow the English cues' lengths
    /// in characters (not in words), and that each fit two lines of <see cref="CueBuilder.MaxCharsLine"/> wherever the
    /// text allows: a translation runs longer than the English, and dealing out words by count put 24 Swedish and 52
    /// Spanish lines of one film over the limit (run 50). Null for a unit too long to search (the old split is used).</summary>
    private static List<string>? Balanced(string[] words, IReadOnlyList<int> weights)
    {
        int k = weights.Count, n = words.Length;
        const int MaxPartWords = 40;
        if (n > k * MaxPartWords || n > 400) return null;
        var pre = new int[n + 1];
        for (var i = 0; i < n; i++) pre[i + 1] = pre[i] + words[i].Length;
        int Len(int a, int b) => pre[b] - pre[a] + (b - a - 1);
        // the longest line of the most even two-line layout of words[a..b)
        int Line(int a, int b)
        {
            var whole = Len(a, b);
            if (whole <= CueBuilder.MaxCharsLine) return whole;
            var best = whole;
            for (var i = a + 1; i < b; i++) best = Math.Min(best, Math.Max(Len(a, i), Len(i, b)));
            return best;
        }
        double totalW = weights.Sum(), chars = Len(0, n);
        var target = weights.Select(w => chars * w / totalW).ToArray();
        double Cost(int j, int a, int b)
        {
            double dev = (Len(a, b) - target[j]) / Math.Max(target[j], 12);
            var over = Line(a, b) - CueBuilder.MaxCharsLine;
            var pause = b == n || ",.;:?!…".Contains(words[b - 1][^1]) ? 0 : 0.05;   // a cue ends best at a pause
            return dev * dev + pause + (over > 0 ? 100 + 10.0 * over : 0);
        }
        var dp = new double[k + 1, n + 1];
        var from = new int[k + 1, n + 1];
        for (var j = 0; j <= k; j++) for (var b = 0; b <= n; b++) dp[j, b] = double.PositiveInfinity;
        dp[0, 0] = 0;
        for (var j = 1; j <= k; j++)
            for (var b = j; b <= n - (k - j); b++)
                for (var a = Math.Max(j - 1, b - MaxPartWords); a < b; a++)
                {
                    if (double.IsPositiveInfinity(dp[j - 1, a])) continue;
                    var c = dp[j - 1, a] + Cost(j - 1, a, b);
                    if (c < dp[j, b]) { dp[j, b] = c; from[j, b] = a; }
                }
        if (double.IsPositiveInfinity(dp[k, n])) return null;
        var parts = new string[k];
        for (int j = k, b = n; j > 0; b = from[j, b], j--) parts[j - 1] = string.Join(' ', words[from[j, b]..b]);
        return parts.ToList();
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
    /// Lyrics ("♪ … ♪") are translated without the marks, apart from the spoken lines round them, and marked again.
    /// <summary>A line that runs up to half a second into the next one ends where the next begins (English subtitles
    /// often overlap by ~0.1 s: the two lines flickered on screen together). A longer overlap, a sign shown during the
    /// dialogue, is meant and kept (run 172).</summary>
    public static List<Cue> TrimOverlaps(List<Cue> cues)
    {
        for (var i = 0; i + 1 < cues.Count; i++)
        {
            var over = cues[i].End - cues[i + 1].Start;
            if (over > 0 && over <= 0.5 && cues[i + 1].Start - cues[i].Start >= 0.5) cues[i].End = cues[i + 1].Start;
        }
        return cues;
    }

    /// <summary>A line that gives speakers dashes ("- Where?\n- Here.", or "- Here." answering the line before).</summary>
    public static bool Speakers(string text) => text.Split('\n').Any(l => l.TrimStart().StartsWith("- ", StringComparison.Ordinal));

    public static List<Cue> Translate(IReadOnlyList<Cue> original, Func<IReadOnlyList<string>, string[]> translate)
    {
        var top = original.Select(c => Placement.IsTop(c.Text)).ToArray();
        var level = original.Select((c, i) => top[i] ? new Cue(c.Start, c.End, Placement.Strip(c.Text)) : c).ToList();
        var italic = level.Select(c => Italics.IsWhole(c.Text)).ToArray();
        var plain = level.Select((c, i) => italic[i] ? new Cue(c.Start, c.End, Italics.Strip(c.Text)) : c).ToList();
        var sung = plain.Select(c => Lyrics.IsMarked(c.Text) && Lyrics.Strip(c.Text) != c.Text).ToArray();
        var cues = plain.Select((c, i) => sung[i] ? new Cue(c.Start, c.End, Lyrics.Strip(c.Text)) : c).ToList();
        var units = new List<List<int>>();
        // a line with speaker dashes is a unit of its own: shared with its neighbour, the words were dealt out by length
        // and the dashes landed anywhere ("I never told -" / "Told what? - Anything…", run 215)
        var turns = cues.Select(c => Speakers(c.Text)).ToArray();
        foreach (var u in Units(cues))   // a unit never mixes sung and spoken lines, nor italic and upright ones
            for (var p = 0; p < u.Count; p++)
                if (p == 0 || turns[u[p]] || turns[u[p - 1]] || sung[u[p]] != sung[u[p - 1]] || italic[u[p]] != italic[u[p - 1]] || top[u[p]] != top[u[p - 1]]) units.Add(new List<int> { u[p] }); else units[^1].Add(u[p]);
        var texts = units.Select(u => string.Join(' ', u.Select(i => cues[i].Text.Replace('\n', ' ')))).ToList();
        var hyp = translate(texts);
        var outp = cues.Select(c => new Cue(c.Start, c.End, c.Text)).ToList();
        for (var j = 0; j < units.Count; j++)
        {
            var u = units[j];
            var parts = Split(hyp[j], u.Select(i => cues[i].Text.Length).ToList());
            for (var p = 0; p < u.Count; p++)
                outp[u[p]] = new Cue(cues[u[p]].Start, cues[u[p]].End, sung[u[p]] && parts[p].Trim().Length > 0 ? Lyrics.Wrap(CueBuilder.Wrap(parts[p])) : CueBuilder.Wrap(parts[p]));
        }
        // in start order: a long line split in two beside a line overlapping it (a sign during the dialogue) left its second
        // half after the next line, and the check task would call the file damaged and remake it again (run 183)
        var res = TrimOverlaps(ReadingTime(SplitLong(MergeEmpty(outp)).OrderBy(c => c.Start).ToList()));
        if (italic.Any(x => x) || top.Any(x => x))
            foreach (var c in res)   // after merging and splitting: the style of the English cue under the cue's middle
            {
                var mid = (c.Start + c.End) / 2;
                var k = cues.FindIndex(x => x.Start <= mid && mid < x.End);
                if (k >= 0 && italic[k]) c.Text = Italics.Wrap(c.Text);
                if (k >= 0 && top[k]) c.Text = Placement.Top + c.Text;
            }
        return res;
    }

    /// <summary>A translation too long for two lines of <see cref="CueBuilder.MaxCharsLine"/> (Wrap then gives two
    /// over-long lines) is shown as two cues one after the other, as subtitlers do, when it is on screen for at least
    /// 2 × <see cref="CueBuilder.MinDur"/>: cut where both halves fit two lines, best after a punctuation mark and near
    /// the middle, its time shared by length. Run 80: 3-17 such cues per file on the server, 43-55 characters a line
    /// (keep in step with _split_long in engine/asubz_engine/translate.py).</summary>
    public static List<Cue> SplitLong(List<Cue> cues)
    {
        var res = new List<Cue>(cues.Count);
        foreach (var c in cues)
        {
            var flat = c.Text.Replace('\n', ' ');
            var dur = c.End - c.Start;
            var w = flat.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // two speakers whose turns don't each get a line ("- Hur gick det med mötet med / advokaten och banken i
            // morse? - Bra."): one cue per speaker when both fit, rather than a dash mid-line or a cut mid-turn (run 216)
            var turn = w.Length > 2 && w[0] == "-" && w.Count(x => x == "-") == 2 ? Array.IndexOf(w, "-", 1) : -1;
            var lines = c.Text.Split('\n');
            if (turn > 0 && dur >= 2 * CueBuilder.MinDur && !(lines.Length == 2 && lines.All(l => l.StartsWith("- ", StringComparison.Ordinal)))
                && CueBuilder.Fits(string.Join(' ', w[..turn])) && CueBuilder.Fits(string.Join(' ', w[turn..])))
            {
                Cut(res, c, string.Join(' ', w[..turn]), string.Join(' ', w[turn..]));
                continue;
            }
            if (CueBuilder.Fits(flat) || dur < 2 * CueBuilder.MinDur || w.Length < 4) { res.Add(c); continue; }
            int best = -1; var bestCost = double.MaxValue;
            for (var i = 2; i <= w.Length - 2; i++)
            {
                string a = string.Join(' ', w[..i]), b = string.Join(' ', w[i..]);
                if (!CueBuilder.Fits(a) || !CueBuilder.Fits(b)) continue;
                var cost = Math.Abs(a.Length - b.Length) / (double)flat.Length + (",.;:?!…".Contains(a[^1]) ? 0 : 0.3);
                if (cost < bestCost) { bestCost = cost; best = i; }
            }
            if (best < 0) { res.Add(c); continue; }
            Cut(res, c, string.Join(' ', w[..best]), string.Join(' ', w[best..]));
        }
        return res;
    }

    /// <summary>The cue as two, one after the other, its time shared by length.</summary>
    private static void Cut(List<Cue> res, Cue c, string first, string second)
    {
        var cut = Math.Clamp(c.Start + (c.End - c.Start) * first.Length / (first.Length + second.Length),
            c.Start + CueBuilder.MinDur, c.End - CueBuilder.MinDur);
        res.Add(new Cue(c.Start, cut - CueBuilder.Gap / 2, CueBuilder.Wrap(first)));
        res.Add(new Cue(cut + CueBuilder.Gap / 2, c.End, CueBuilder.Wrap(second)));
    }

    /// <summary>A translation runs longer than the English whose timing it keeps: a cue that reads faster than
    /// <see cref="CueBuilder.MaxCps"/> stays up into the pause after it, never past the next cue (less
    /// <see cref="CueBuilder.Gap"/>) or <see cref="CueBuilder.MaxDur"/>, and never gets shorter. Run 77: 41-72 cues per
    /// episode read over 20 characters a second; this helps those followed by a pause (keep in step with
    /// _reading_time in engine/asubz_engine/translate.py).</summary>
    public const double EarlyMax = 0.3;

    public static List<Cue> ReadingTime(List<Cue> cues)
    {
        for (var i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            var need = c.Start + c.Text.Replace('\n', ' ').Length / CueBuilder.MaxCps;
            if (need <= c.End) continue;
            var limit = Math.Min(i + 1 < cues.Count ? cues[i + 1].Start - CueBuilder.Gap : need, c.Start + CueBuilder.MaxDur);
            c.End = Math.Max(c.End, Math.Min(need, limit));
        }
        // then, for what still reads too fast, an earlier start: at most EarlyMax before the English timing, never into
        // the previous cue. Run 78, on the same files: 295 → 242 fast cues (0.5 s: 220, but a line that early runs ahead
        // of the speech)
        for (var i = 0; i < cues.Count; i++)
        {
            var c = cues[i];
            var want = c.End - c.Text.Replace('\n', ' ').Length / CueBuilder.MaxCps;
            if (want >= c.Start) continue;
            var floor = Math.Max(c.Start - EarlyMax, i > 0 ? cues[i - 1].End + CueBuilder.Gap : 0);
            c.Start = Math.Min(c.Start, Math.Max(floor, want));
        }
        return cues;
    }
}
