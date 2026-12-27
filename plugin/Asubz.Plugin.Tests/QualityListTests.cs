using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 210: the quality list ("check these first") kept videos that had been deleted.</summary>
public class QualityListTests
{
    [Fact]
    public void Deleted_videos_leave_the_list_but_those_on_an_offline_share_stay()
    {
        var media = Directory.CreateTempSubdirectory("asubz-quality-media").FullName;
        var kept = Path.Combine(media, "Kept.mkv"); File.WriteAllText(kept, "v");
        var deleted = Path.Combine(media, "Deleted.mkv");                                   // folder still has files: gone
        var offline = Path.Combine(Directory.CreateTempSubdirectory("asubz-unmounted").FullName, "Film.mkv");   // empty folder: maybe unmounted
        var store = new QualityStore(Directory.CreateTempSubdirectory("asubz-quality").FullName);
        foreach (var p in new[] { kept, deleted, offline })
            store.Set(p, new QualityStore.Entry { Name = Path.GetFileName(p), Source = "transcribed", UnsureShare = 0.1, WhenUtc = DateTime.UtcNow });

        Assert.Equal(1, store.ForgetGone());

        Assert.Equal(new[] { kept, offline }.OrderBy(x => x), store.Snapshot().Keys.OrderBy(x => x));
        Assert.Equal(0, store.ForgetGone());
    }
}
