using Asubz.Plugin.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using Xunit;

/// <summary>The scheduled task's order: on the server it went episode 1 of every series, then episode 2 of every series.</summary>
public class WorkOrderTests
{
    private static Episode Ep(string path, DateTime added) => new() { Path = path, DateCreated = added };

    [Fact]
    public void Newest_additions_first_and_a_season_in_episode_order()
    {
        var old = new DateTime(2025, 3, 1, 10, 0, 0, DateTimeKind.Utc);
        var today = new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);
        var items = new BaseItem[]
        {
            Ep("/tv/A/S01E02.mkv", old), Ep("/tv/B/S01E02.mkv", today.AddMinutes(3)), Ep("/tv/A/S01E01.mkv", old.AddMinutes(1)),
            Ep("/tv/B/S01E10.mkv", today.AddMinutes(1)), Ep("/tv/B/S01E01.mkv", today.AddMinutes(5)),
        };
        Assert.Equal(new[] { "/tv/B/S01E01.mkv", "/tv/B/S01E02.mkv", "/tv/B/S01E10.mkv", "/tv/A/S01E01.mkv", "/tv/A/S01E02.mkv" },
            GenerateSubtitlesTask.WorkOrder(items).Select(i => i.Path));
    }
}
