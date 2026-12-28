using System.Text.RegularExpressions;

namespace Asubz.Plugin.Local;

/// <summary>Batch helpers around <see cref="OpusMt"/>, plus guards against Opus-MT's subtitle-corpus habits
/// (measured on the real models, see docs/deep-dive-log.md run 3):
/// <list type="bullet">
/// <item>sounds and interjections ("Hmm.", "Ha ha", "♪ ♪", "AAAH!") came out as invented sentences ("Jag vet inte.");
/// they are kept as they are;</item>
/// <item>a dialogue line "- Where? - Here." lost its second speaker; each turn is now translated on its own;</item>
/// <item>two or more sentences in one go lost one of them ("Where are you going? I'm going to Karma." → "Jag ska till
/// Karma."): measured on this library's own files (run 32), such passages kept a median 67 % of their words in Swedish
/// against 100 % for a single sentence; each sentence is now translated on its own, see <see cref="Sentences"/>;</item>
/// <item>outputs gained a leading dash or a made-up second line ("Herregud. - Vad är det?"); trimmed off when the
/// English has no dialogue dash.</item>
/// <item>runaway outputs (measured on 49,646 cue pairs on the server, 0.24 %): loops ("Nej, nej, …" twenty times for
/// eight "no"s, "no sé, no sé, …"), an untranslatable name copied and a stock sentence added ("Werner Spitz. Jag är
/// här för att träffa dig."), and long invented text (an EU regulation for a line of Japanese); see <see cref="Tame"/>.</item>
/// </list></summary>
public static partial class OpusMtTranslator
{
    [GeneratedRegex(@"^(h+m+|m+|m+-?h+m+|u+h+-?h+u+h+|u+h+|u+m+|a+h*|a+r+g+h*|h+a+|(ha)+|(ha-)+ha|l+a+|o+w+|e+r+m*|h+e+h+|t+s+k+|p+f+t*|g+r+r*|y+a+h+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Interjection();

    [GeneratedRegex(@",\s+")]
    private static partial Regex ClauseBreak();

    [GeneratedRegex(@"\s+-\s+")]
    private static partial Regex TurnBreak();

    [GeneratedRegex(@"^-\s*")]
    private static partial Regex LeadingDash();

    /// <summary>True when the text is only sounds: no letters at all (♪, ...), or every word an interjection.</summary>
    public static bool IsNonSpeech(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim('.', ',', '!', '?', '…', '-', '"', '“', '”', '\'', '(', ')', '[', ']'))
            .Where(w => w.Length > 0).ToList();
        if (!text.Any(char.IsLetter)) return true;
        return words.All(w => !w.Any(char.IsLetter) || Interjection().IsMatch(w));
    }

    /// <summary>Dialogue turns of a line that starts with a dash ("- Where? - Here." → "Where?", "Here."), else the line.</summary>
    public static List<string> Turns(string text)
    {
        var t = text.Trim();
        if (!t.StartsWith('-')) return new List<string> { t };
        return TurnBreak().Split(LeadingDash().Replace(t, "")).Where(x => x.Length > 0).ToList();
    }

    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
        { "mr", "mrs", "ms", "dr", "st", "jr", "sr", "prof", "vs", "lt", "sgt", "capt", "col", "gen", "mt", "ft", "etc", "approx" };

    /// <summary>The sentences of one turn ("Ah, sweet! That means he's gonna do it." → "Ah, sweet!", "That means he's
    /// gonna do it."). A sentence ends at . ? ! or … (closing quotes allowed) before a word that starts with a capital or
    /// a digit, except after a title ("Dr.", "Mr.") or initials ("C.A.R.L.", "U.S."). Keep in step with sentences() in
    /// engine/asubz_engine/translate.py.</summary>
    public static List<string> Sentences(string text)
    {
        var toks = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var res = new List<string>();
        var start = 0;
        for (var i = 0; i < toks.Length - 1; i++)
            if (EndsSentence(toks[i]) && StartsSentence(toks[i + 1]))
            {
                res.Add(string.Join(' ', toks[start..(i + 1)])); start = i + 1;
            }
        if (start < toks.Length) res.Add(string.Join(' ', toks[start..]));
        return res;
    }

    private static bool EndsSentence(string token)
    {
        var core = token.TrimEnd('"', '”', '\'', ')');
        if (core.EndsWith('?') || core.EndsWith('!') || core.EndsWith('…')) return true;
        if (!core.EndsWith('.')) return false;
        var w = core.TrimEnd('.').TrimStart('"', '“', '\'', '(');
        if (Abbreviations.Contains(w)) return false;
        return !(w.Length > 0 && w.Split('.').All(s => s.Length == 1 && char.IsLetter(s[0])));   // initials
    }

    private static bool StartsSentence(string token)
    {
        var t = token.TrimStart('"', '“', '\'', '(', '¿', '¡');
        return t.Length > 0 && (char.IsUpper(t[0]) || char.IsDigit(t[0]));
    }

    /// <summary>Removes a leading dash and anything after an invented " - " turn, for a source without dialogue dashes.</summary>
    public static string Clean(string output, string source = "")
    {
        var o = LeadingDash().Replace(output.Trim(), "");
        if (TurnBreak().IsMatch(source)) return o;   // the English has an inner dash ("I was - well - tired"): keep
        var m = TurnBreak().Match(o);
        return (m.Success && m.Index > 0 ? o[..m.Index] : o).Trim();
    }

    [GeneratedRegex(@"[\p{L}\p{N}']+[^\p{L}\p{N}']*")]
    private static partial Regex WordToken();

    private static List<string> Words(string text) => WordToken().Matches(text).Select(m => m.Value).ToList();

    private static string Key(string token) => new string(token.Where(ch => char.IsLetterOrDigit(ch) || ch == '\'').ToArray()).ToLowerInvariant();

    /// <summary>Longest run of one n-gram repeated back to back.</summary>
    private static int LongestRun(IReadOnlyList<string> keys, int n)
    {
        var best = 1;
        for (var i = 0; i + n <= keys.Count; i++)
        {
            var k = 1;
            while (i + (k + 1) * n <= keys.Count && Enumerable.Range(0, n).All(j => keys[i + k * n + j] == keys[i + j])) k++;
            best = Math.Max(best, k);
        }
        return best;
    }

    /// <summary>Keeps runaway model output in check, against the English it came from: a word or 2-3-word phrase
    /// repeated back to back more often than in the English (one more, and three, are always fine) is cut to that count; a
    /// copied untranslatable source with text invented after it, or an output far longer than the source, gives the
    /// English back unchanged (names and foreign words read the same in every language).</summary>
    public static string Tame(string output, string source)
    {
        var src = source.Trim();
        var srcKeys = Words(src).Select(Key).ToList();
        var tokens = Words(output);
        var prefix = tokens.Count > 0 ? output[..output.IndexOf(tokens[0], StringComparison.Ordinal)] : output;
        var cut = false;
        for (var n = 1; n <= 3; n++)
        {
            var cap = Math.Max(3, LongestRun(srcKeys, n) + 1);
            var keys = tokens.Select(Key).ToList();
            for (var i = 0; i + n <= tokens.Count; i++)
            {
                var k = 1;
                while (i + (k + 1) * n <= keys.Count && Enumerable.Range(0, n).All(j => keys[i + k * n + j] == keys[i + j])) k++;
                if (k <= cap) continue;
                tokens.RemoveRange(i + cap * n, (k - cap) * n);
                keys.RemoveRange(i + cap * n, (k - cap) * n);
                cut = true;
            }
        }
        var o = cut ? (prefix + string.Concat(tokens)).Trim().TrimEnd(',').Trim() : output.Trim();
        var core = src.TrimEnd('.', '!', '?', '…', ',', ' ');
        if (core.Length >= 4 && o.Length > src.Length + 3 && o.StartsWith(core, StringComparison.OrdinalIgnoreCase)) return src;
        if (o.Length > 2.5 * src.Length + 20) return src;
        return o;
    }

    /// <summary>Translates <paramref name="texts"/> with the guards above; <paramref name="translate"/> does the model work.</summary>
    public static string[] Guarded(IReadOnlyList<string> texts, Func<IReadOnlyList<string>, string[]> translate)
    {
        var res = new string[texts.Count];
        var segs = new List<string>();
        var owner = new List<(int Text, List<(int From, int Count)> Spans)>();
        for (var i = 0; i < texts.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(texts[i])) { res[i] = ""; continue; }
            if (IsNonSpeech(texts[i])) { res[i] = texts[i].Trim(); continue; }
            var turns = Turns(texts[i]);
            var spans = new List<(int From, int Count)>();
            foreach (var turn in turns)
            {
                var ss = Sentences(turn);
                spans.Add((segs.Count, ss.Count));
                segs.AddRange(ss);
            }
            owner.Add((i, spans));
        }
        var outp = segs.Count > 0 ? translate(segs) : Array.Empty<string>();
        RetryDropped(segs, outp, translate);
        foreach (var (i, spans) in owner)
        {
            var parts = spans.Select(sp => string.Join(' ', Enumerable.Range(sp.From, sp.Count)
                    .Select(k => IsNonSpeech(segs[k]) ? segs[k] : Tame(Clean(outp[k], segs[k]), segs[k]))
                    .Where(p => p.Length > 0)))
                .Select(p => p.Length > 0 ? p : "…").ToList();
            res[i] = spans.Count == 1 && !texts[i].TrimStart().StartsWith('-') ? parts[0] : string.Join(' ', parts.Select(p => "- " + p));
        }
        return res;
    }

    /// <summary>Opus-MT sometimes condenses a sentence with commas to its first clause: "We ain't got no more bourbon though,
    /// I can tell you that." came back as "Vi har inte mer bourbon." (run 49: 5 of 986 lines of a film). A segment of 8+
    /// words that came back with under 45% of its words is translated again clause by clause (split at commas, clauses
    /// of at least 3 words) and the result kept when it holds more of the text.</summary>
    public static void RetryDropped(IReadOnlyList<string> segs, string[] outp, Func<IReadOnlyList<string>, string[]> translate)
    {
        var redo = new List<(int Seg, int From, int Count)>();
        var clauses = new List<string>();
        for (var k = 0; k < segs.Count; k++)
        {
            var n = Words(segs[k]).Count;
            if (n < 8 || Words(outp[k] ?? "").Count >= 0.45 * n || !ClauseBreak().IsMatch(segs[k])) continue;
            var parts = new List<string>();
            // a clause break is a comma before a space: "10,000" and "1,5" stay whole (run 75)
            foreach (var piece in ClauseBreak().Split(segs[k]).Select(x => x.Trim().TrimEnd(',')).Where(x => x.Length > 0))
                if (parts.Count > 0 && (Words(piece).Count < 3 || Words(parts[^1]).Count < 3)) parts[^1] += ", " + piece;
                else parts.Add(piece);
            if (parts.Count < 2) continue;
            redo.Add((k, clauses.Count, parts.Count));
            clauses.AddRange(parts);
        }
        if (redo.Count == 0) return;
        var again = translate(clauses);
        foreach (var (k, from, count) in redo)
        {
            var joined = string.Join(", ", Enumerable.Range(from, count).Select(c => Clause(again[c], clauses[c], c > from)).Where(x => x.Length > 0));
            if (joined.Length == 0) continue;
            var end = segs[k].TrimEnd() is { Length: > 0 } t && ".?!…".Contains(t[^1]) ? t[^1].ToString() : "";
            if (Words(joined).Count > Words(outp[k] ?? "").Count) outp[k] = joined + end;
        }
    }

    /// <summary>A clause's translation inside a sentence: no full stop, and lowercase after the first clause unless the
    /// English clause starts with a name ("I" is capitalised by rule, not as a name).</summary>
    private static string Clause(string? translated, string source, bool inner)
    {
        var t = (translated ?? "").Trim().TrimEnd('.', ',');
        if (!inner || t.Length < 2 || !char.IsUpper(t[0])) return t;
        var first = (Words(source).FirstOrDefault() ?? "").TrimEnd(" ,.!?…;:\"-".ToCharArray());
        var name = first.Length > 0 && char.IsUpper(first[0]) && first != "I" && !first.StartsWith("I'", StringComparison.Ordinal);
        return name ? t : char.ToLowerInvariant(t[0]) + t[1..];
    }

    /// <summary>Translates all texts, batching texts of similar length together (less padding, faster).</summary>
    public static string[] TranslateAll(OpusMt mt, IReadOnlyList<string> texts, int batch, CancellationToken ct, IProgress<double>? progress = null)
    {
        return Guarded(texts, FirstReports((segs, p) => Batched(mt, segs, batch, ct, p), progress));
    }

    /// <summary>The model work with progress for its first call only: the clause retry counted from 0 again, and the
    /// task's bar went back near the end of each language (run 227).</summary>
    public static Func<IReadOnlyList<string>, string[]> FirstReports(Func<IReadOnlyList<string>, IProgress<double>?, string[]> run, IProgress<double>? progress)
    {
        var first = true;
        return segs =>
        {
            var p = first ? progress : null;
            first = false;
            return run(segs, p);
        };
    }

    private static string[] Batched(OpusMt mt, IReadOnlyList<string> texts, int batch, CancellationToken ct, IProgress<double>? progress)
    {
        var res = new string[texts.Count];
        var order = Enumerable.Range(0, texts.Count).OrderBy(i => texts[i].Length).ToArray();
        for (var k = 0; k < order.Length; k += batch)
        {
            var idx = order.Skip(k).Take(batch).ToArray();
            var outp = mt.Translate(idx.Select(i => texts[i]).ToArray(), ct);
            for (var j = 0; j < idx.Length; j++) res[idx[j]] = outp[j];
            progress?.Report(Math.Min(1.0, (k + idx.Length) / (double)order.Length));
        }
        return res;
    }
}
