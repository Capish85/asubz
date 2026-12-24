using Asubz.Plugin.Services;
using Xunit;

public class StreamPickerTests
{
    [Fact]
    public void Skips_commentary_even_when_it_has_more_channels()
    {
        var pick = StreamPicker.Pick(new[]
        {
            new AudioCandidate(1, "eng", 2, true, "Stereo", false),
            new AudioCandidate(2, "eng", 6, false, "Director's Commentary", false),
        });
        Assert.Equal(1, pick!.Index);
    }

    [Fact]
    public void Prefers_default_then_more_channels()
    {
        var pick = StreamPicker.Pick(new[]
        {
            new AudioCandidate(1, "swe", 2, false, null, false),
            new AudioCandidate(2, "eng", 6, false, null, false),
            new AudioCandidate(3, "eng", 2, true, null, false),
        });
        Assert.Equal(3, pick!.Index);
        pick = StreamPicker.Pick(new[] { new AudioCandidate(1, null, 2, false, null, false), new AudioCandidate(2, null, 6, false, null, false) });
        Assert.Equal(2, pick!.Index);
    }

    [Fact]
    public void Flagged_commentary_is_last_resort_but_still_chosen_if_alone()
    {
        Assert.Equal(5, StreamPicker.Pick(new[] { new AudioCandidate(5, null, 2, true, "Kommentar", false) })!.Index);
        Assert.Null(StreamPicker.Pick(Array.Empty<AudioCandidate>()));
    }
}

public class NamingTests
{
    [Theory]
    [InlineData("eng", "en")] [InlineData("SWE", "sv")] [InlineData("spa", "es")] [InlineData("por", null)] [InlineData(null, null)]
    public void Normalizes_language_codes(string? input, string? expected) => Assert.Equal(expected, SubtitleNaming.Normalize(input));

    [Fact]
    public void Builds_paths_next_to_media()
    {
        var media = Path.Combine("movies", "Foo (2020)", "Foo (2020).mkv");
        Assert.Equal(Path.Combine("movies", "Foo (2020)", "Foo (2020).sv.asubz.srt"), SubtitleNaming.PathFor(media, "sv", true));
        Assert.Equal(Path.Combine("movies", "Foo (2020)", "Foo (2020).en.srt"), SubtitleNaming.PathFor(media, "en", false));
        Assert.True(SubtitleNaming.IsAsubzFile("x.en.asubz.srt"));
    }
}

public class ExtractorTests
{
    [Fact]
    public void Downmixes_multichannel_with_centre_boost_and_maps_the_stream()
    {
        Assert.Contains("FC", AudioExtractor.BuildFilter(6));
        Assert.DoesNotContain("FC", AudioExtractor.BuildFilter(2));
        var a = AudioExtractor.BuildArgs("in.mkv", 3, 6, "out.flac");
        Assert.Equal("0:3", a[a.ToList().IndexOf("-map") + 1]);
        Assert.Equal("out.flac", a[^1]);
    }
}
