using Asubz.Plugin.Local;
using Xunit;

/// <summary>Untagged Japanese audio comes out as English-looking gibberish; it must not be translated.</summary>
public class LanguageCheckTests
{
    private static List<Word> Words(string text, Func<string, int> pieces) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select((w, i) => new Word(i, i + 0.5, w, pieces(w))).ToList();

    private static string Repeat(string s, int words)
    {
        var parts = s.Split(' ');
        return string.Join(' ', Enumerable.Range(0, words).Select(i => parts[i % parts.Length]));
    }

    // from One Piece 100's transcript; pieces as the model's 1,024-token vocabulary spells them (about 1 per 3 letters)
    private const string Japanese = "Oashino Okokuni, Shitoshizukuno Amemofianakuna Takara San and Notskishinga Nagarata. Doran no Sakinikibo Midasbeku, Shitobito Avukio Tennis. Shakunetsu no daichi waima. Kanasuki domo tomoni kodai na uneri nitsumare teita.";
    private const string English = "I told you, we can't stay here. The police will come back tonight and they're going to search the whole house. Get your things, call Sarah, and meet me at the car. We don't have much time, so hurry.";

    private static int Approx(string w) => Math.Max(1, w.Count(char.IsLetter) / 3);

    [Fact]
    public void Japanese_gibberish_is_not_English()
    {
        var score = LanguageCheck.Score(Words(Repeat(Japanese, 300), Approx));
        Assert.NotNull(LanguageCheck.NotEnglish(score));
    }

    [Fact]
    public void Plain_English_is_English()
    {
        var score = LanguageCheck.Score(Words(Repeat(English, 300), w => w.Length >= 9 ? 3 : 1));
        Assert.True(score < 0.6, $"score {score}");
        Assert.Null(LanguageCheck.NotEnglish(score));
    }

    [Fact]
    public void Names_after_a_full_stop_and_I_dont_count_as_mid_sentence_capitals()
    {
        var w = Words(Repeat("Stop. Sarah? I am here. Go! Now.", 300), _ => 1);
        Assert.Equal(0, LanguageCheck.Score(w));   // every capital starts a sentence or is "I"
    }

    [Fact]
    public void Too_few_words_to_judge() =>
        Assert.Null(LanguageCheck.Score(Words(Repeat(Japanese, 100), Approx)));

    [Fact]
    public void Words_count_their_pieces()
    {
        var w = ParakeetTdt.Words(new[] { new ParakeetTdt.Token(" Shi", 0, 0.1), new ParakeetTdt.Token("to", 0.1, 0.2), new ParakeetTdt.Token("shi", 0.2, 0.3),
            new ParakeetTdt.Token("zu", 0.3, 0.4), new ParakeetTdt.Token(" the", 0.4, 0.5) }, 0);
        Assert.Equal(new[] { 4, 1 }, w.Select(x => x.Pieces));
    }

    [Fact]
    public void Real_english_scores_stay_clear_of_the_threshold()
    {
        // run 34, the model's own token splits: English up to 1.43 (Slow Horses), Japanese from 4.16
        Assert.Null(LanguageCheck.NotEnglish(1.43, 0.934, 3000));
        Assert.NotNull(LanguageCheck.NotEnglish(4.16, 0.95, 3000));
    }

    [Fact]
    public void Low_model_confidence_marks_speech_too_sparse_to_score()
    {
        Assert.Contains("model confidence 0.65", LanguageCheck.NotEnglish(null, 0.65, 400));   // Swedish: 100-120 words in 12 min
        Assert.Null(LanguageCheck.NotEnglish(null, 0.65, 40));     // too little to judge
        Assert.Null(LanguageCheck.NotEnglish(null, 0.93, 4000));   // hardest English measured
    }

    [Fact]
    public void Speech_written_in_another_script_is_not_english()
    {
        // Cohere Transcribe 2 on One Piece (run 95): Japanese script with a few English-sounding stretches
        const string jp = "So, just a minute, we will see the second chance. So,君の答えを道は必ず続いているよ。まだ見たことのない。海へ 青く広い世界の果てに君と帰るべき場所がある。僕たちは永遠に遠い。昔そう決めていた。 ついにサンジとプリンの血塗られた結婚式が始まった";
        var jpWords = Enumerable.Repeat(jp, 3).SelectMany(l => l.Split(' ')).Select((t, i) => new Word(i, i + 1, t)).ToList();
        var share = LanguageCheck.NonLatinShare(jpWords);
        Assert.NotNull(share);
        Assert.Contains("not Latin script", LanguageCheck.NotEnglish(0.6, 0.89, 1000, share));
        // English with accented names and a stray symbol stays English
        var en = Enumerable.Repeat("Señor Zoë Björk said déjà vu, naïve café façade — £5 Ångström", 20)
            .SelectMany(l => l.Split(' ')).Select((t, i) => new Word(i, i + 1, t)).ToList();
        Assert.Equal(0, LanguageCheck.NonLatinShare(en));
        Assert.Null(LanguageCheck.NonLatinShare(en.Take(5).ToList()));   // too few letters to judge
    }
}
