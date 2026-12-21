namespace Asubz.Plugin.Local;

/// <summary>Tells English transcripts from speech in another language that the English-only model wrote down as
/// English-looking gibberish ("Oashino Okokuni, Shitoshizukuno"). That happens when audio has no language tag:
/// One Piece and Naruto (Japanese, untagged) gave sv/es files with up to 40% lines copied from that gibberish.
/// Two signs, measured on this library (docs/deep-dive-log.md, run 32):
/// - words the model had to spell with 4+ tokens: English transcripts 8-13%, the Japanese ones 13-49%;
/// - capitalised words mid-sentence (it capitalises what it takes for names): English 2-7%, Japanese 10-48%.
/// Score = long/0.20 + capitals/0.12: English transcripts 0.63-1.14, Japanese 1.86-6.40.</summary>
public static class LanguageCheck
{
    public const double Threshold = 1.5;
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

    private static bool EndsSentence(string text) => text.TrimEnd('"', '\'', ')').EndsWith('.') || text.EndsWith('?') || text.EndsWith('!');

    /// <summary>The skip reason when the score says the speech isn't English, else null.</summary>
    public static string? NotEnglish(double? score) =>
        score is { } s && s >= Threshold
            ? $"the speech doesn't sound like English (score {s.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}): untagged audio in another language? Tag the audio track's language to have it skipped by tag"
            : null;
}
