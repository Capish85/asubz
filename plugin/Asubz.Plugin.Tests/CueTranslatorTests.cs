using Asubz.Plugin.Local;
using Xunit;

/// <summary>Expected values come from engine/asubz_engine/translate.py, so the plugin and the GPU engine split
/// translations over cues the same way.</summary>
public class CueTranslatorTests
{
    [Theory]
    [InlineData("a b c d e f g h", new[] { 10, 30 }, new[] { "a b", "c d e f g h" })]
    [InlineData("Hej då", new[] { 5, 5, 5 }, new[] { "Hej", "då", "" })]
    [InlineData("ett två tre fyra fem", new[] { 12, 12 }, new[] { "ett två tre", "fyra fem" })]   // by characters: 11 and 8, not 7 and 12
    [InlineData("Beroende på flera viktiga variabler, mig själv, bland dem, brittiska, vi vet medan du är här att det", new[] { 40, 44, 20 },
        new[] { "Beroende på flera viktiga variabler,", "mig själv, bland dem, brittiska, vi vet medan", "du är här att det" })]   // at a pause, each fits
    [InlineData("x", new[] { 3, 4 }, new[] { "x", "" })]
    [InlineData("uno dos tres cuatro cinco seis siete", new[] { 20, 5, 9 }, new[] { "uno dos tres cuatro", "cinco", "seis siete" })]
    [InlineData("a b c d", new[] { 1, 1, 1, 1 }, new[] { "a", "b", "c", "d" })]
    [InlineData("p q r s t u", new[] { 7, 7 }, new[] { "p q r", "s t u" })]
    public void Split_matches_python(string text, int[] weights, string[] expected) =>
        Assert.Equal(expected, CueTranslator.Split(text, weights));

    [Fact]
    public void Units_match_python()
    {
        var cues = new[] { C(0, 1, "Hello there,"), C(1.1, 2, "my friend."), C(2.1, 3, "How"), C(3.05, 4, "are"), C(4.1, 5, "you"),
            C(5.1, 6, "doing"), C(6.1, 7, "today"), C(9, 10, "Bye"), C(10.1, 11, "\"Quote\"") };
        var u = CueTranslator.Units(cues);
        Assert.Equal(new[] { new[] { 0, 1 }, new[] { 2, 3, 4, 5 }, new[] { 6 }, new[] { 7, 8 } }, u.Select(x => x.ToArray()).ToArray());
    }

    [Fact]
    public void Short_translation_never_leaves_an_empty_cue()
    {
        var cues = new[] { C(1, 2, "Yes, I"), C(2.1, 3, "really"), C(3.1, 4, "do.") };
        var res = CueTranslator.Translate(cues, t => t.Select(_ => "Ja.").ToArray());
        var c = Assert.Single(res);
        Assert.Equal((1.0, 4.0, "Ja."), (c.Start, c.End, c.Text));
    }

    [Fact]
    public void Timing_is_kept_and_long_lines_are_wrapped()
    {
        var cues = new[] { C(0, 2, "I think that we should go"), C(2.1, 4, "to the station before it gets dark.") };
        var res = CueTranslator.Translate(cues, t => t.Select(_ => "Jag tycker att vi borde gå till stationen innan det blir mörkt ute ikväll.").ToArray());
        // starts are the English ones; an end only grows for reading speed, never onto the next cue (run 77)
        Assert.Equal(0.0, res[0].Start);
        Assert.InRange(res[1].Start, 2.1 - CueTranslator.EarlyMax, 2.1);   // a fast line may start a little early (run 78)
        Assert.True(res[1].Start >= res[0].End + CueBuilder.Gap - 1e-9);
        Assert.InRange(res[0].End, 2.0, 2.1 - CueBuilder.Gap);
        Assert.True(res[1].End >= 4.0);
        Assert.All(res, c => Assert.All(c.Text.Split('\n'), l => Assert.True(l.Length <= CueBuilder.MaxCharsLine)));
        Assert.Equal("Jag tycker att vi borde gå till stationen innan det blir mörkt ute ikväll.", string.Join(' ', res.Select(c => c.Text.Replace('\n', ' '))));
    }

    [Fact]
    public void Text_too_long_for_two_lines_still_gets_two_even_lines()
    {
        var t = "Había algo individual en la gran granja, un acabado más inusual y cuidado por los detalles que nadie vio";
        Assert.Equal("Había algo individual en la gran granja, un acabado\nmás inusual y cuidado por los detalles que nadie vio", CueBuilder.Wrap(t));   // same as cues.py _wrap
        Assert.Equal(new string('x', 60), CueBuilder.Wrap(new string('x', 60)));
    }

    private static Cue C(double s, double e, string t) => new(s, e, t);
}
