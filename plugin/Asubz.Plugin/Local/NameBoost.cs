namespace Asubz.Plugin.Local;

/// <summary>Steers a speech model's greedy decoding toward the video's character names (contextual biasing, as NeMo's
/// boosting tree): the names' spellings form a letter tree, and at each step the word pieces that start a name (at a
/// word start) or go on with the one begun get a bonus on their logit before the best piece is picked. Any split of a
/// name into pieces counts, since the model may write "▁Atre|ides" or "▁At|re|ides". A name the model half-hears
/// ("Breath" for "Reed", 2 Jan 2027) then wins; where it hears something else clearly, the bonus is too small to change
/// it. Names that are also common words ("Reed", "Will") get a smaller bonus. The probabilities kept for each piece are
/// the model's own, without the bonus.</summary>
public sealed class NameBoost
{
    private readonly List<Dictionary<char, int>> _next = new() { new() };   // letter tree: node → letter → node
    private readonly List<float> _bonus = new() { 0 };                       // the largest bonus of the names through it
    private readonly IReadOnlyList<string?> _pieces;
    private readonly Dictionary<char, List<int>> _byFirst = new();           // pieces by their first letter
    private readonly Dictionary<int, List<(int Id, int To)>> _moves = new(); // node → pieces that stay in the tree

    public int Count { get; }

    private readonly HashSet<int> _starts = new();   // the pieces a name may begin with

    /// <param name="pieces">The model's word pieces by id ("▁" starts a word).</param>
    /// <param name="names">Each name with its bonus (logits). "Feyd-Rautha" also counts as its parts.</param>
    public NameBoost(IReadOnlyList<string?> pieces, IEnumerable<(string Name, float Bonus)> names)
    {
        _pieces = pieces;
        for (var i = 0; i < pieces.Count; i++)
            if (pieces[i] is { Length: > 0 } p && !p.StartsWith('<'))
            {
                if (!_byFirst.TryGetValue(p[0], out var l)) _byFirst[p[0]] = l = new();
                l.Add(i);
            }
        foreach (var (name, bonus) in names)
        {
            if (bonus <= 0 || string.IsNullOrWhiteSpace(name)) continue;
            var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var spellings = new List<string> { "▁" + string.Join("▁", words) };
            if (name.Contains('-')) spellings.AddRange(name.Split('-', ' ').Where(x => x.Length >= 3).Select(x => "▁" + x));
            var added = false;
            foreach (var sp in spellings.Distinct())
            {
                if (Segment(sp, ByText) is not [var first, ..]) continue;
                _starts.Add(first);
                var node = 0;
                foreach (var ch in sp)
                {
                    if (!_next[node].TryGetValue(ch, out var to)) { to = _next.Count; _next.Add(new()); _bonus.Add(0); _next[node][ch] = to; }
                    if (ch != '▁') _bonus[to] = Math.Max(_bonus[to], bonus);   // the word start alone earns nothing
                    node = to;
                }
                added = true;
            }
            if (added) Count++;
        }
    }

    private Dictionary<string, int>? _byText;
    private Dictionary<string, int> ByText
    {
        get
        {
            if (_byText is not null) return _byText;
            _byText = new(StringComparer.Ordinal);
            for (var i = 0; i < _pieces.Count; i++)
                if (_pieces[i] is { Length: > 0 } p && !p.StartsWith('<')) _byText.TryAdd(p, i);
            return _byText;
        }
    }

    /// <summary>The fewest pieces that spell the text, or null when the pieces can't.</summary>
    public static List<int>? Segment(string text, IReadOnlyDictionary<string, int> byText)
    {
        var best = new int[text.Length + 1]; var from = new int[text.Length + 1]; var piece = new int[text.Length + 1];
        Array.Fill(best, int.MaxValue); best[0] = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (best[i] == int.MaxValue) continue;
            for (var j = i + 1; j <= Math.Min(text.Length, i + 24); j++)
                if (best[i] + 1 < best[j] && byText.TryGetValue(text[i..j], out var id))
                { best[j] = best[i] + 1; from[j] = i; piece[j] = id; }
        }
        if (best[text.Length] == int.MaxValue) return null;
        var res = new List<int>();
        for (var k = text.Length; k > 0; k = from[k]) res.Add(piece[k]);
        res.Reverse();
        return res;
    }

    /// <summary>The pieces that, from <paramref name="node"/>, spell on along a name, with the node each reaches.</summary>
    private List<(int Id, int To)> Moves(int node)
    {
        if (_moves.TryGetValue(node, out var m)) return m;
        m = new();
        foreach (var (first, ids) in _byFirst)
        {
            if (!_next[node].ContainsKey(first)) continue;
            foreach (var id in ids)
            {
                var at = node; var ok = true;
                foreach (var ch in _pieces[id]!)
                    if (!_next[at].TryGetValue(ch, out at)) { ok = false; break; }
                // a name is only begun with the first piece of its shortest spelling: any piece that starts it ("▁I" for
                // "Irulan", "▁H" for "Harkonnen") is a word or letter everywhere, and a bonus on those looped the
                // decoder (Dune: "I'm going to the hospital." 50 times, "Iron Hunt." over and over; run 356)
                if (ok && (node != 0 || _starts.Contains(id))) m.Add((id, at));
            }
        }
        return _moves[node] = m;
    }

    /// <summary>The piece to emit from state <paramref name="node"/> (0: not inside a name): the highest logit once the
    /// bonuses of the pieces that start or continue a name are added. A name is not begun again with the piece just
    /// written (<paramref name="last"/>): the bonus would feed a loop ("Ijamis Ijamis Ijamis").</summary>
    public int Pick(ReadOnlySpan<float> logits, int node, int plainBest, int last = -1)
    {
        var best = plainBest; var score = logits[plainBest];
        for (var pass = node != 0 ? 0 : 1; pass < 2; pass++)
            foreach (var (id, to) in Moves(pass == 0 ? node : 0))
                if (id < logits.Length && !(pass == 1 && id == last) && logits[id] + _bonus[to] > score) { best = id; score = logits[id] + _bonus[to]; }
        return best;
    }

    /// <summary>The state after emitting <paramref name="id"/>: further along the name, the start of another, or none.</summary>
    public int Next(int node, int id)
    {
        if (node != 0) foreach (var (i, to) in Moves(node)) if (i == id) return to;
        foreach (var (i, to) in Moves(0)) if (i == id) return to;
        return 0;
    }
}
