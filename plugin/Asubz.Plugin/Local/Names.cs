using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Asubz.Plugin.Local;

/// <summary>Character names from the video's cast (Jellyfin's people: the actors' roles). The speech model mishears
/// invented names ("Ejamis", "Stogar", "Raban" for Jamis, Stilgar, Rabban on Dune: Part Two), Names are fixed in the transcript (the
/// translation model copies names as they are: measured, "Will", "Grace", "Hunter" stay untranslated).</summary>
public static partial class Names
{
    private static HashSet<string>? _words;

    /// <summary>~32,000 common words (from the Opus-MT en-sv vocabulary, Apache-2.0): a heard word in it is taken to be
    /// the word, not a misheard name, unless the speech model was unsure of it.</summary>
    public static HashSet<string> Words
    {
        get
        {
            if (_words is not null) return _words;
            using var gz = new GZipStream(new MemoryStream(Assets.Read("words.txt.gz")), CompressionMode.Decompress);
            using var r = new StreamReader(gz);
            return _words = new HashSet<string>(r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        }
    }

    private static string Letters(string s) => new(s.Where(char.IsLetter).Select(char.ToLowerInvariant).ToArray());

    /// <summary>The words of the roles that are names: capitalised, 4 letters or more, not common words ("Princess",
    /// "Baron", "Paul" are left out: heard right anyway). "Feyd-Rautha" stays whole.</summary>
    public static List<string> FromRoles(IEnumerable<string?> roles)
    {
        var res = new List<string>();
        foreach (var role in roles)
        {
            if (string.IsNullOrWhiteSpace(role)) continue;
            foreach (var raw in RoleWord().Matches(role).Select(m => m.Value))
            {
                var t = raw.Trim('\'', '-');
                if (t.Length < 4 || !char.IsUpper(t[0]) || Letters(t).Length < 4) continue;
                if (Words.Contains(Letters(t)) || t.Split('-').All(p => Words.Contains(Letters(p))) || Describing.Contains(Letters(t))) continue;
                if (!res.Contains(t)) res.Add(t);
            }
        }
        return res;
    }

    [GeneratedRegex(@"[\p{L}][\p{L}'\-]*")] private static partial Regex RoleWord();

    /// <summary>Role words that describe, lower case: never steered toward as names.</summary>
    private static readonly HashSet<string> Describing = new(StringComparer.Ordinal)
    {
        "young", "younger", "old", "older", "elder", "elderly", "little", "teen", "teenage", "adult", "baby", "kid", "child",
        "narrator", "voice", "host", "announcer", "uncredited", "archive", "footage", "self", "himself", "herself",
    };

    /// <summary>Names to steer the decoding toward (<see cref="NameBoost"/>), from the roles: each part of a role
    /// ("Reed Richards / Mr. Fantastic" has two) that holds a word that isn't a common word gives all its capitalised
    /// words of 3 letters or more, the common ones marked ("Reed"). A part made only of common words ("Invisible Woman",
    /// "The Thing") gives none: those words are heard right as words. Words that say what the role is, not who
    /// ("Young Bill Randa", "Narrator", "Older Sam"), are left out (run 359: a server's 400 most-listed roles).</summary>
    public static List<(string Name, bool Common)> ForBoost(IEnumerable<string?> roles)
    {
        var res = new List<(string Name, bool Common)>();
        foreach (var role in roles)
        {
            if (string.IsNullOrWhiteSpace(role)) continue;
            foreach (var part in role.Split('/', '(', ')', ','))
            {
                var ws = RoleWord().Matches(part).Select(m => m.Value.Trim('\'', '-'))
                    .Where(t => t.Length >= 3 && char.IsUpper(t[0]) && Letters(t).Length >= 3 && !Describing.Contains(Letters(t))).ToList();
                bool Common(string t) => Words.Contains(Letters(t)) || t.Split('-').All(p => Words.Contains(Letters(p)));
                if (ws.Count == 0 || ws.All(Common)) continue;
                foreach (var t in ws)
                    if (!res.Any(r => r.Name == t)) res.Add((t, Common(t)));
            }
        }
        return res;
    }

    private static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1]; var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++) cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>The name a heard spelling is close to, or null: within 1 letter for names under 7 letters, 2 for longer,
    /// and fewer than half the letters.</summary>
    public static string? Closest(string heard, IReadOnlyList<string> names)
    {
        var h = Letters(heard);
        if (h.Length < 3) return null;
        string? best = null; var bestD = int.MaxValue;
        foreach (var n in names)
        {
            var l = Letters(n);
            if (h == l) return null;   // already right
            if (h == l + "s") return null;   // a plural ("the Harkonnens")
            var d = Distance(h, l);
            if (d <= (l.Length < 7 ? 1 : 2) && d * 2 < l.Length && d < bestD) { best = n; bestD = d; }
        }
        return best;
    }

    /// <summary>Words fixed to the cast's names. A word is changed when it is close to a name and either not a common word
    /// (heard with less than 0.95 confidence) or a common word heard with less than 0.6; two words are joined when together
    /// they are a name ("Feyd Routha") and neither is a confident common word. Punctuation and a possessive stay.</summary>
    public static List<Word> Fix(IReadOnlyList<Word> words, IReadOnlyList<string> names)
    {
        if (names.Count == 0) return words.ToList();
        var res = new List<Word>(words.Count);
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (Changeable(w) && Split(w.Text) is var (pre, core, post) && Closest(core, names) is { } one)
            {
                res.Add(w with { Text = pre + one + post, Prob = Math.Max(w.Prob, 0.9) });
                continue;
            }
            if (i + 1 < words.Count && Changeable(w) && Changeable(words[i + 1]) && words[i + 1].Start - w.End < 0.3
                && !Closest2Right(w, names) && Split(w.Text) is var (p1, c1, s1) && s1.Length == 0
                && Split(words[i + 1].Text) is var (_, c2, s2) && (names.FirstOrDefault(n => Letters(n) == Letters(c1 + c2)) ?? Closest(c1 + c2, names)) is { } two && Letters(c1).Length >= 2 && Letters(c2).Length >= 2)
            {
                res.Add(new Word(w.Start, words[i + 1].End, p1 + two + s2, w.Pieces + words[i + 1].Pieces, 0.9));
                i++;
                continue;
            }
            res.Add(w);
        }
        return res;
    }

    private static bool Closest2Right(Word w, IReadOnlyList<string> names) =>
        names.Any(n => Letters(n) == Letters(Split(w.Text).Core));   // the first word is a name already

    private static bool Changeable(Word w)
    {
        var core = Letters(Split(w.Text).Core);
        if (core.Length == 0) return false;
        // a short common word is never a misheard name: "let's" became "Leto's", "lies" "Liet" with Leto and Liet in the
        // cast (run 179, Dune: Part Two transcripts with the first film's cast added)
        return Words.Contains(core) ? core.Length >= 5 && w.Prob < 0.6 : w.Prob < 0.95;
    }

    /// <summary>A word as leading punctuation, the word, and what follows it (punctuation, "'s").</summary>
    public static (string Pre, string Core, string Post) Split(string text)
    {
        var m = WordParts().Match(text);
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value) : ("", text, "");
    }

    // "Raban's" → Raban + 's; "Jamis'" → Jamis + ' (a lazy word with "s'" split it as "Jami" + "s'")
    [GeneratedRegex(@"^([^\p{L}]*)([\p{L}][\p{L}\-]*?)((?:'s)?[^\p{L}]*)$")] private static partial Regex WordParts();
}
