using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 215: a line with speaker dashes shared a translation unit with the line before it, and its words were
/// dealt out by length: "I never told -" / "Told what? - Anything…".</summary>
public class SpeakerTranslationTests
{
    [Theory]
    [InlineData("I never told", "- Told what? - Anything.")]
    [InlineData("So when I went down there", "- Did you see him? - No, he was gone.")]
    [InlineData("Well,", "- Yes. - No.")]
    public void Speaker_dashes_stay_on_their_own_line(string before, string turns)
    {
        var cues = new List<Cue> { new(0, 1.9, before), new(2, 3.9, turns) };
        var outp = CueTranslator.Translate(cues, xs => xs.ToArray());
        Assert.Equal(before, outp[0].Text.Replace('\n', ' '));
        Assert.Equal(turns, outp[1].Text.Replace('\n', ' '));
        Assert.All(outp[1].Text.Split('\n'), l => Assert.StartsWith("- ", l));
    }

    [Fact]
    public void A_sentence_over_two_plain_lines_is_still_translated_whole()
    {
        var cues = new List<Cue> { new(0, 1.9, "I was going to"), new(2, 3.9, "the store.") };
        var seen = new List<string>();
        CueTranslator.Translate(cues, xs => { seen.AddRange(xs); return xs.ToArray(); });
        Assert.Equal(new[] { "I was going to the store." }, seen);
    }
}
