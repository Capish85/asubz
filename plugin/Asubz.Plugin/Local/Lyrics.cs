namespace Asubz.Plugin.Local;

/// <summary>Singing in the transcript, found to leave the songs over the credits out (BurnedIn.OutsideOf), and the "♪"
/// marks of subtitle text. Sung lines are no longer marked "♪ … ♪" (run 362: too often slow speech over a score, or
/// shouting, was taken for singing; the user chose to leave lyrics alone). A phrase (words split at 0.6 s pauses, 7 s at
/// most) of 3+ words is taken for singing when the VAD hears hardly any speech under it (mean probability under 0.2: it
/// is trained on speech, not on singing over music), its words are drawn out (0.07 s or more per letter; speech runs
/// about 0.055) and it has no "!" (shouting over gunfire also scores low on the VAD). Run 108 on the nine accuracy
/// clips with Cohere: 16 sung phrases caught (11 of 24 the official subtitles mark ♪, 4 of a song they leave out, one
/// more lyric), 6 spoken ones; singing as clear as speech (Family Guy's musical numbers) is not caught.</summary>
public static class Lyrics
{
    public const string Note = "♪";

    /// <summary>A song is sung phrases close together: each phrase counts only with <see cref="SongPhrases"/> of them (itself
    /// too) starting within <see cref="SongWindow"/> seconds. Run 360: a handheld-camera horror film had 15 lines marked,
    /// each shouted or cried into the woods ("♪ Josh, where are you? ♪"), minutes apart; now none. On the nine clips the
    /// 11 phrases on official lyrics all stay, the others 21 → 12 (some of them songs the official subtitles leave out).</summary>
    public const int SongPhrases = 3;
    public const double SongWindow = 30;

    /// <summary>The sung phrases that are part of a song (<see cref="SongPhrases"/>).</summary>
    public static List<(double A, double B)> Sung(IReadOnlyList<Word> words, float[] probs, double sampleRate = 16000) =>
        InSongs(Phrases(words, probs, sampleRate));

    public static List<(double A, double B)> InSongs(List<(double A, double B)> phrases) =>
        phrases.Where(p => phrases.Count(q => Math.Abs(q.A - p.A) <= SongWindow) >= SongPhrases).ToList();

    /// <summary>The cues without their lyric lines (a line marked ♪, ♫ or "# ", a dialogue dash before it or not); a cue
    /// left with nothing goes, one left with one dashed line loses its dash. A "♪ ♪" alone is music, not words: it goes
    /// too.</summary>
    public static List<Cue> WithoutMarked(IReadOnlyList<Cue> cues)
    {
        var res = new List<Cue>();
        foreach (var c in cues)
        {
            var lines = c.Text.Split('\n');
            var kept = lines.Where(l => !IsMarked(l.TrimStart().TrimStart('-').TrimStart())).ToList();
            if (kept.Count == lines.Length) { res.Add(c); continue; }
            if (kept.Count == 0) continue;
            if (kept.Count == 1) kept[0] = kept[0].TrimStart().StartsWith('-') ? kept[0].TrimStart().TrimStart('-').TrimStart() : kept[0];
            res.Add(new Cue(c.Start, c.End, string.Join('\n', kept)));
        }
        return res;
    }

    /// <summary>The words outside the phrases (a word by its middle).</summary>
    public static List<Word> Without(IReadOnlyList<Word> words, IReadOnlyList<(double A, double B)> phrases) =>
        words.Where(w => !phrases.Any(p => (w.Start + w.End) / 2 >= p.A && (w.Start + w.End) / 2 <= p.B)).ToList();

    /// <summary>Every phrase that sounds sung, on its own.</summary>
    public static List<(double A, double B)> Phrases(IReadOnlyList<Word> words, float[] probs, double sampleRate = 16000)
    {
        var res = new List<(double, double)>();
        if (probs.Length == 0) return res;
        var window = 512.0 / sampleRate;
        var cur = new List<Word>();
        void Close()
        {
            if (cur.Count >= 3 && !cur.Any(w => w.Text.Contains('!')))
            {
                int i = Math.Max(0, (int)(cur[0].Start / window)), j = Math.Min(probs.Length, (int)(cur[^1].End / window) + 1);
                if (j > i)
                {
                    double sum = 0; for (var k = i; k < j; k++) sum += probs[k];
                    var letters = cur.Sum(w => Math.Max(1, w.Text.Count(char.IsLetter)));
                    if (sum / (j - i) < 0.2 && cur.Sum(w => w.End - w.Start) / letters >= 0.07) res.Add((cur[0].Start, cur[^1].End));
                }
            }
            cur.Clear();
        }
        foreach (var w in words.OrderBy(w => w.Start))
        {
            if (cur.Count > 0 && (w.Start - cur[^1].End > 0.6 || w.End - cur[0].Start > 7)) Close();
            cur.Add(w);
        }
        Close();
        return res;
    }

    /// <summary>Starts with a lyric mark: ♪, ♫ or a "#" with a space after it ("# Happy birthday #"; not "#1 fan"). Only ♪
    /// was known before run 168, so lyrics marked the other ways went to the translator marks and all.</summary>
    public static bool IsMarked(string text)
    {
        var t = text.TrimStart();
        return t.StartsWith(Note, StringComparison.Ordinal) || t.StartsWith('♫') || (t.StartsWith('#') && (t.Length == 1 || char.IsWhiteSpace(t[1])));
    }

    /// <summary>The text without the ♪ marks (and #, which some subtitles use), or the text itself when nothing else is
    /// left ("♪ ♪" stays a sound).</summary>
    public static string Strip(string text)
    {
        // "#" only at a line's ends, where it marks a song: "♪ We're #1 ♪" kept its "#" no more (run 231)
        var t = string.Join(' ', text.Replace(Note, " ").Replace('♫', ' ').Split('\n').Select(l => l.Trim().Trim('#')));
        var flat = string.Join(' ', t.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length == 0 ? text : flat;
    }

    public static string Wrap(string text) => $"{Note} {text.Trim()} {Note}";
}
