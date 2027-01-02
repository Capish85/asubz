namespace Asubz.Plugin.Local;

/// <summary>Song lyrics in the transcript, marked "♪ … ♪" as subtitlers do. A phrase (words split at 0.6 s pauses, 7 s at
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

    /// <summary>Cues mostly (60 %+ of their time) inside sung phrases get "♪ " and " ♪" round their text.</summary>
    public static int Mark(List<Cue> cues, IReadOnlyList<(double A, double B)> sung)
    {
        var n = 0;
        if (sung.Count == 0) return 0;
        foreach (var c in cues)
        {
            var len = c.End - c.Start;
            if (len <= 0 || IsMarked(c.Text)) continue;
            var inside = sung.Sum(s => Math.Max(0, Math.Min(s.B, c.End) - Math.Max(s.A, c.Start)));
            if (inside >= 0.6 * len) { c.Text = Wrap(c.Text); n++; }
        }
        return n;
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
