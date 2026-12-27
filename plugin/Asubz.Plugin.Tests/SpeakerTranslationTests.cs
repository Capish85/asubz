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

    [Theory]   // run 216: a translated turn too long for one line put the next dash mid-line, or the cut fell mid-turn
    [InlineData("- Hur gick det med mötet med advokaten och banken i morse? - Bra.", "- Hur gick det med mötet med advokaten och banken i morse?", "- Bra.")]
    [InlineData("- Ja. - Nej, det tror jag inte alls på, för han sa något helt annat till mig igår kväll.", "- Ja.", "- Nej, det tror jag inte alls på, för han sa något helt annat till mig igår kväll.")]
    public void Two_long_turns_become_one_cue_per_speaker(string text, string first, string second)
    {
        var outp = CueTranslator.SplitLong(new List<Cue> { new(0, 5, CueBuilder.Wrap(text)) });
        Assert.Equal(new[] { first, second }, outp.Select(c => c.Text.Replace('\n', ' ')));
        Assert.True(outp[0].End < outp[1].Start);
    }

    [Fact]
    public void Two_turns_that_each_have_a_line_stay_one_cue()
    {
        var c = new Cue(0, 5, CueBuilder.Wrap("- Var har du varit? - Hos min syster."));
        Assert.Single(CueTranslator.SplitLong(new List<Cue> { c }));
    }
}
