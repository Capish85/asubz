using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>2 Jan 2027: a film's credits marker covers its mid- and post-credits scenes; their dialogue was dropped.</summary>
public class CreditsDialogueTests
{
    private static IEnumerable<Word> Run(double start, int n, double prob = 0.95) =>
        Enumerable.Range(0, n).Select(i => new Word(start + i * 0.4, start + i * 0.4 + 0.3, "word", 1, prob));

    [Fact]
    public void A_scene_inside_the_credits_is_kept_but_the_song_and_stray_words_are_not()
    {
        var words = Run(0, 200).ToList();                                // the film
        words.AddRange(Run(1000, 10));                                   // a mid-credits scene
        words.AddRange(Run(1100, 12));                                   // the credits song
        words.AddRange(Run(1200, 3));                                    // a few words over the credits music
        words.AddRange(Run(1300, 10, prob: 0.3));                        // murmur the model isn't sure of
        var credits = new List<(double, double)> { (900, 1400) };
        var sung = new List<(double, double)> { (1099, 1110) };
        var kept = BurnedIn.OutsideOf(words, credits, credits, sung);
        Assert.Equal(210, kept.Count);
        Assert.Contains(kept, w => w.Start >= 1000 && w.Start < 1010);
        Assert.DoesNotContain(kept, w => w.Start >= 1100);
    }

    [Fact]
    public void An_intro_is_left_out_whatever_is_said_in_it()
    {
        var words = Run(0, 20).Concat(Run(100, 200)).ToList();
        var intro = new List<(double, double)> { (0, 30) };
        Assert.Equal(200, BurnedIn.OutsideOf(words, intro, new List<(double, double)>(), new List<(double, double)>()).Count);
    }
}
