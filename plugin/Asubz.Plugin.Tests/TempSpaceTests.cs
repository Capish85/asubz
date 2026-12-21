using Asubz.Plugin.Services;
using Xunit;

/// <summary>Extracted audio needs room on the temp drive: when it hasn't, the run stops instead of filling the disk.</summary>
public class TempSpaceTests
{
    private const long MB = 1048576;
    private static readonly long Hour = TimeSpan.FromHours(1).Ticks;

    [Fact]
    public void Enough_room_or_unknown_free_space_goes_ahead()
    {
        Assert.Null(SubtitleGenerator.TempShortfall(10_000 * MB, 2 * Hour, 2));
        Assert.Null(SubtitleGenerator.TempShortfall(null, 2 * Hour, 2));
    }

    [Fact]
    public void Surround_needs_twice_the_room_of_mono()
    {
        // 2 h: mono ~242 MB + 200 MB margin; two tracks ~484 MB + margin
        Assert.Null(SubtitleGenerator.TempShortfall(500 * MB, 2 * Hour, 1));
        var why = SubtitleGenerator.TempShortfall(500 * MB, 2 * Hour, 2);
        Assert.NotNull(why);
        Assert.Contains("500 MB free", why);
    }

    [Fact]
    public void Unknown_run_time_counts_as_three_hours() =>
        Assert.NotNull(SubtitleGenerator.TempShortfall(600 * MB, null, 2));
}
