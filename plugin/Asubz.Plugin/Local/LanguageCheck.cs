namespace Asubz.Plugin.Local;

/// <summary>Tells English transcripts from speech in another language that the English-only model wrote down as
/// English-looking gibberish ("Oashino Okokuni, Shitoshizukuno"). That happens when audio has no language tag:
/// One Piece and Naruto (Japanese, untagged) gave sv/es files with up to 40% lines copied from that gibberish.
/// Two signs, measured on this library (docs/deep-dive-log.md, run 32):
/// - words the model had to spell with 4+ tokens: English transcripts 8-13%, the Japanese ones 13-49%;
/// - capitalised words mid-sentence (it capitalises what it takes for names): English 2-7%, Japanese 10-48%.
/// Score = long/0.20 + capitals/0.12. Run 32 estimated it offline (English 0.63-1.14, Japanese 1.86-6.40); measured
/// with the model's own token splits (run 34) it is English 0.88-1.43 (Slow Horses highest), Japanese 4.16-6.43.
/// The model's mean token confidence separates as well: English 0.934-0.983, Japanese 0.61-0.70, Swedish 0.65-0.68,
/// and works on fewer words (the Swedish clips gave 100-120 words in 12 minutes, too few for the score).</summary>
public static class LanguageCheck
{
    public const double Threshold = 2.5;
    public const double ConfidenceFloor = 0.80;
    private const int MinTokens = 100;
    private const int MinWords = 150;

    /// <summary>Null when there are too few words to judge.</summary>
    public static double? Score(IReadOnlyList<Word> words)
    {
        int n = 0, longWords = 0, capitals = 0;
        var sentenceStart = true;
        foreach (var w in words)
        {
            var letters = new string(w.Text.Where(char.IsLetter).ToArray());
            if (letters.Length == 0) { sentenceStart |= EndsSentence(w.Text); continue; }
            n++;
            if (w.Pieces >= 4) longWords++;
            if (!sentenceStart && letters.Length >= 3 && char.IsUpper(letters[0]) && letters.Skip(1).All(char.IsLower)) capitals++;
            sentenceStart = EndsSentence(w.Text);
        }
        return n < MinWords ? null : longWords / (double)n / 0.20 + capitals / (double)n / 0.12;
    }

    /// <summary>Share of the letters that are not Latin script (null under <see cref="MinLetters"/> letters). Parakeet only
    /// writes Latin letters; Cohere Transcribe 2 is multilingual and writes Japanese speech in Japanese script despite
    /// being asked for English (run 95: One Piece and Naruto clips), where the score above stays low (0.54-1.13) and its
    /// confidence is over the floor on half of them (0.72-0.92).</summary>
    public static double? NonLatinShare(IReadOnlyList<Word> words)
    {
        int letters = 0, other = 0;
        foreach (var w in words)
            foreach (var ch in w.Text)
            {
                if (!char.IsLetter(ch)) continue;
                letters++;
                if (ch > '\u024F' && ch is < '\u1E00' or > '\u1EFF') other++;   // past Latin Extended-B, outside Latin Extended Additional
            }
        return letters < MinLetters ? null : other / (double)letters;
    }

    public const int MinLetters = 200;
    public const double NonLatinThreshold = 0.10;

    /// <summary>Share of capitalised words mid-sentence in a finished subtitle file (not "I", "I'm", "I've"), for subtitles made before
    /// the check above existed. Run 47 on this library (all 88 English files Asubz made): real English at most 0.077,
    /// the One Piece/Naruto gibberish 0.152 and up; the hard-English bench clips at most 0.067. The threshold sits nearer
    /// the gibberish: a miss leaves a file as it is, a false alarm would remove good subtitles. Null under 150 such words.</summary>
    public static double? TextScore(string srt)
    {
        var text = string.Join(' ', srt.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !char.IsDigit(l[0])));
        int mid = 0, caps = 0; var start = true;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"[A-Za-z][A-Za-z']*|[.?!…]"))
        {
            var w = m.Value;
            if (w is "." or "?" or "!" or "…") { start = true; continue; }
            if (!start && w != "I" && !w.StartsWith("I'", StringComparison.Ordinal)) { mid++; if (char.IsUpper(w[0])) caps++; }   // I, I'm, I've: always capitals
            start = false;
        }
        return mid < MinWords ? null : caps / (double)mid;
    }

    public const double TextThreshold = 0.13;

    /// <summary>True when an English subtitle file reads like another language spelled as English.</summary>
    public static bool TextLooksForeign(string srt) => TextScore(srt) is { } s && s >= TextThreshold;

    private static bool EndsSentence(string text) => text.TrimEnd('"', '\'', ')').EndsWith('.') || text.EndsWith('?') || text.EndsWith('!');

    /// <summary>The skip reason when the score or the model's confidence says the speech isn't English, else null.</summary>
    public static string? NotEnglish(double? score, double? confidence = null, int tokens = 0, double? nonLatin = null)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string? sign = nonLatin is { } nl && nl >= NonLatinThreshold ? $"{nl.ToString("P0", inv)} of the letters are not Latin script"
            : score is { } s && s >= Threshold ? $"score {s.ToString("F2", inv)}"
            : confidence is { } c && tokens >= MinTokens && c < ConfidenceFloor ? $"model confidence {c.ToString("F2", inv)}"
            : null;
        return sign is null ? null
            : $"the speech doesn't sound like English ({sign}): untagged audio in another language? Tag the audio track's language to have it skipped by tag";
    }
}
