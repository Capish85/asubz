using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 231: every "#" went, so "♪ We're #1 ♪" was translated as "We're 1".</summary>
public class LyricsStripTests
{
    [Theory]
    [InlineData("♪ We're #1 ♪", "We're #1")]
    [InlineData("♪ Sing it, #blessed ♪", "Sing it, #blessed")]
    [InlineData("# Happy birthday #", "Happy birthday")]
    [InlineData("#Happy birthday#", "Happy birthday")]
    [InlineData("♫ La la ♫", "La la")]
    [InlineData("♪ ♪", "♪ ♪")]
    public void Only_lyric_marks_are_taken_off(string text, string want) => Assert.Equal(want, Lyrics.Strip(text));
}
