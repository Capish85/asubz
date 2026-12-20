using System.Text.RegularExpressions;

namespace Asubz.Plugin.Local;

/// <summary>Batch helpers around <see cref="OpusMt"/>, plus guards against Opus-MT's subtitle-corpus habits
/// (measured on the real models, see docs/deep-dive-log.md run 3):
/// <list type="bullet">
/// <item>sounds and interjections ("Hmm.", "Ha ha", "♪ ♪", "AAAH!") came out as invented sentences ("Jag vet inte.");
/// they are kept as they are;</item>
/// <item>a dialogue line "- Where? - Here." lost its second speaker; each turn is now translated on its own;</item>
/// <item>outputs gained a leading dash or a made-up second line ("Herregud. - Vad är det?"); trimmed off when the
/// English has no dialogue dash.</item>
/// </list></summary>
public static partial class OpusMtTranslator
{
    [GeneratedRegex(@"^(h+m+|m+|m+-?h+m+|u+h+-?h+u+h+|u+h+|u+m+|a+h*|a+r+g+h*|h+a+|(ha)+|(ha-)+ha|l+a+|o+w+|e+r+m*|h+e+h+|t+s+k+|p+f+t*|g+r+r*|y+a+h+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Interjection();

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

    /// <summary>Removes a leading dash and anything after an invented " - " turn, for a source without dialogue dashes.</summary>
    public static string Clean(string output, string source = "")
    {
        var o = LeadingDash().Replace(output.Trim(), "");
        if (TurnBreak().IsMatch(source)) return o;   // the English has an inner dash ("I was - well - tired"): keep
        var m = TurnBreak().Match(o);
        return (m.Success && m.Index > 0 ? o[..m.Index] : o).Trim();
    }

    /// <summary>Translates <paramref name="texts"/> with the guards above; <paramref name="translate"/> does the model work.</summary>
    public static string[] Guarded(IReadOnlyList<string> texts, Func<IReadOnlyList<string>, string[]> translate)
    {
        var res = new string[texts.Count];
        var segs = new List<string>();
        var owner = new List<(int Text, int From, int Count)>();
        for (var i = 0; i < texts.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(texts[i])) { res[i] = ""; continue; }
            if (IsNonSpeech(texts[i])) { res[i] = texts[i].Trim(); continue; }
            var turns = Turns(texts[i]);
            owner.Add((i, segs.Count, turns.Count));
            segs.AddRange(turns);
        }
        var outp = segs.Count > 0 ? translate(segs) : Array.Empty<string>();
        foreach (var (i, from, count) in owner)
        {
            var parts = Enumerable.Range(from, count)
                .Select(k => IsNonSpeech(segs[k]) ? segs[k] : Clean(outp[k], segs[k]))
                .Select(p => p.Length > 0 ? p : "…").ToList();
            res[i] = count == 1 && !texts[i].TrimStart().StartsWith('-') ? parts[0] : string.Join(' ', parts.Select(p => "- " + p));
        }
        return res;
    }

    /// <summary>Translates all texts, batching texts of similar length together (less padding, faster).</summary>
    public static string[] TranslateAll(OpusMt mt, IReadOnlyList<string> texts, int batch, CancellationToken ct, IProgress<double>? progress = null) =>
        Guarded(texts, segs => Batched(mt, segs, batch, ct, progress));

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
