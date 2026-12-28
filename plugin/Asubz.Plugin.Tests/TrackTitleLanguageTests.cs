using Asubz.Plugin.Services;
using MediaBrowser.Model.Entities;
using Xunit;

/// <summary>Run 228: an untagged track inside the video titled "English" or "Swedish" had no language.</summary>
public class TrackTitleLanguageTests
{
    private static MediaStream Track(string? lang, string? title, int index = 2) =>
        new() { Type = MediaStreamType.Subtitle, Index = index, Language = lang, Title = title, Codec = "subrip" };

    [Theory]
    [InlineData("English", "en")]
    [InlineData("English SDH", "en")]
    [InlineData("Swedish", "sv")]
    [InlineData("Spanish (Latin America)", "es")]
    [InlineData("HI", null)]
    [InlineData("IT", null)]
    [InlineData("Director", null)]
    [InlineData(null, null)]
    public void An_untagged_track_s_title_names_its_language(string? title, string? want) =>
        Assert.Equal(want, SubtitleNaming.Of(Track(null, title), "/m/Film.mkv"));

    [Fact]
    public void The_tag_wins_over_the_title() => Assert.Equal("sv", SubtitleNaming.Of(Track("swe", "English"), "/m/Film.mkv"));

    [Fact]
    public void An_untagged_English_track_is_a_source_to_translate_from()
    {
        var streams = new List<MediaStream> { new() { Type = MediaStreamType.Video, Index = 0 }, Track(null, "English", 1) };
        Assert.NotNull(EnglishText.Pick(streams, "/m/Film.mkv", null));
    }
}
