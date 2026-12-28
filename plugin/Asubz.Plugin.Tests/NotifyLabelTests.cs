using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.TV;
using Xunit;

/// <summary>Run 239: a double episode was announced as its first half; a missing series name left a leading space.</summary>
public class NotifyLabelTests
{
    [Fact]
    public void Episodes_are_labelled_in_full()
    {
        Assert.Equal("Show S01E02 · Pilot", Notifier.Label(new Episode { SeriesName = "Show", ParentIndexNumber = 1, IndexNumber = 2, Name = "Pilot" }));
        Assert.Equal("Show S02E01-E02 · Finale", Notifier.Label(new Episode { SeriesName = "Show", ParentIndexNumber = 2, IndexNumber = 1, IndexNumberEnd = 2, Name = "Finale" }));
        Assert.Equal("S01E03", Notifier.Label(new Episode { ParentIndexNumber = 1, IndexNumber = 3 }));
    }
}
