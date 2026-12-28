using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 235: ".foreign" (Jellyfin's other forced flag) and a number after the tag hid the language.</summary>
public class SubtitleFileTagTests
{
    [Theory]
    [InlineData("/m/Film.DE.foreign.srt", "de")]
    [InlineData("/m/Film.DE.2.srt", "de")]
    [InlineData("/m/Film.sv.foreign.srt", "sv")]
    [InlineData("/m/Film.en.hi.srt", "en")]
    [InlineData("/m/Film.Follows.2.srt", null)]
    public void Flags_and_numbers_after_the_tag_are_passed_over(string sub, string? want) =>
        Assert.Equal(want, SubtitleNaming.FromFileName(sub, "/m/Film.mkv"));
}
