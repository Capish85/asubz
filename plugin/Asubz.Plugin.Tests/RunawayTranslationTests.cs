using Asubz.Plugin.Local;
using Xunit;

/// <summary>Opus-MT's runaway outputs, taken from subtitles Asubz wrote on the server (engine tests use the same cases).</summary>
public class RunawayTranslationTests
{
    [Theory]
    // a name or foreign phrase copied, then a stock sentence invented
    [InlineData("Werner Spitz.", "Werner Spitz. Jag är här för att träffa dig.", "Werner Spitz.")]
    [InlineData("Donald!", "Donald, jag är här.", "Donald!")]
    // invented text far longer than the line
    [InlineData("Nanti Shibarunda Todono Ropio, Mundayaru",
        "I enlighet med artikel 2 i förordning (EU) nr 1307/2013 ska kommissionen i enlighet med artikel 3 i förordning (EU) nr 1307/2013 anta",
        "Nanti Shibarunda Todono Ropio, Mundayaru")]
    // loops: cut to one more than the English has, three at least
    [InlineData("Oh go no kane.", "Nej, nej, nej, nej, nej, nej, nej, nej, nej, nej, nej, nej, nej,", "Nej, nej, nej")]
    [InlineData("Ore no saiko no kokukyo aji wagai.", "No sé, no sé, no sé, no sé, no sé, no sé, no sé, no sé, no sé, no sé, no sé", "No sé, no sé, no sé")]
    [InlineData("Go, go, go, you got it, yeah.", "Kör, kör, kör, kör, kör, ja.", "Kör, kör, kör, kör, ja.")]
    public void Runaway_outputs_are_tamed(string english, string output, string expected) =>
        Assert.Equal(expected, OpusMtTranslator.Tame(output, english));

    [Theory]
    [InlineData("Miss it, Tiaru.", "No, no, no.")]                 // three is always fine
    [InlineData("Anyway,", "De todos modos,")]                     // a cue that ends mid-sentence keeps its comma
    [InlineData("Where is the car?", "Var är bilen?")]
    [InlineData("OK.", "OK, då.")]                                 // too short to judge as copied
    [InlineData("I'm going home now, I think.", "Jag tror att jag går hem nu.")]
    public void Normal_translations_are_left_alone(string english, string output) =>
        Assert.Equal(output, OpusMtTranslator.Tame(output, english));

    [Fact]
    public void Guarded_applies_it()
    {
        var res = OpusMtTranslator.Guarded(new[] { "Donald!" }, t => t.Select(_ => "Donald, jag är här.").ToArray());
        Assert.Equal(new[] { "Donald!" }, res);
    }
}
