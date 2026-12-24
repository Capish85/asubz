using Asubz.Plugin.Local;
using Xunit;

namespace Asubz.Plugin.Tests;

/// <summary>Run 122: dashes put on by the voice model survive translation.</summary>
public class DashTranslateTests
{
    [Fact]
    public void Dashed_turns_stay_dashed_after_translation()
    {
        var cues = new List<Cue> { new(1, 4, "- Var är han?\n- Han har gått."), new(5, 7, "Okej.") };
        var outp = CueTranslator.Translate(cues, texts => OpusMtTranslator.Guarded(texts, segs => segs.Select(t => "EN(" + t + ")").ToArray()));
        Assert.StartsWith("- ", outp[0].Text);
        Assert.Contains("\n- ", outp[0].Text);
        Assert.DoesNotContain("-", outp[1].Text.Replace("EN(", ""));
    }

    private static Word W(double s, string t) => new(s, s + 0.4, t);

    [Fact]
    public void Titles_and_initials_do_not_end_a_sentence()
    {
        Assert.Equal(-1, SpeakerTurns.Boundary(new[] { W(0, "I"), W(0.5, "met"), W(1, "Mr."), W(1.5, "Smith.") }));
        Assert.Equal(-1, SpeakerTurns.Boundary(new[] { W(0, "The"), W(0.5, "U.S."), W(1, "Army"), W(1.5, "came.") }));
        Assert.Equal(3, SpeakerTurns.Boundary(new[] { W(0, "Ask"), W(0.5, "Dr."), W(1, "Kay."), W(1.5, "No"), W(2, "way") }));
    }
}
