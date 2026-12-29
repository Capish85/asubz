using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 243: subtitles made for a longer video were translated onto this one.</summary>
public class LongerVideoSubtitleTests
{
    private static List<Cue> Every(double seconds, double until) =>
        Enumerable.Range(0, (int)(until / seconds)).Select(i => new Cue(i * seconds, i * seconds + 2, $"Line {i} of the dialogue here.")).ToList();

    [Fact]
    public void Subtitles_for_a_longer_video_are_not_used()
    {
        var episode = TimeSpan.FromMinutes(44).Ticks;
        Assert.Contains("after the video ends", EnglishText.Unusable(Every(6, 110 * 60), episode));   // a film's
        Assert.Null(EnglishText.Unusable(Every(6, 44 * 60 * 1.043), episode));                        // 23.976 against 25 frames
        Assert.Null(EnglishText.Unusable(Every(6, 44 * 60), episode));
    }
}
