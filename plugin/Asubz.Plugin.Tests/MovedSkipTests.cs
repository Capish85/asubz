using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 255: after a folder was renamed, videos skipped in it were transcribed whole again.</summary>
public class MovedSkipTests
{
    [Fact]
    public void A_skip_follows_the_video_to_its_new_folder()
    {
        var lib = Directory.CreateTempSubdirectory("asubz-mskip").FullName;
        Directory.CreateDirectory(Path.Combine(lib, "Other"));
        File.WriteAllText(Path.Combine(lib, "Other", "keep.txt"), "x");
        var oldDir = Directory.CreateDirectory(Path.Combine(lib, "Anime")).FullName;
        var media = Path.Combine(oldDir, "Ep01.mkv"); File.WriteAllText(media, "japanese audio");
        var twin = Path.Combine(lib, "Other", "Ep01.mkv"); File.WriteAllText(twin, "a different video");
        var store = new FailureStore(Directory.CreateTempSubdirectory("asubz-mskip-state").FullName);
        store.RecordPermanent(media, "there is no speech in it");

        var newDir = Path.Combine(lib, "Anime (2019)");
        Directory.Move(oldDir, newDir);
        var moved = Path.Combine(newDir, "Ep01.mkv");
        Assert.False(store.ShouldSkip(moved));   // not looked for yet
        Assert.Equal(1, store.NoteMoved());
        Assert.False(store.ShouldSkip(twin));    // same name, another video
        Assert.True(store.ShouldSkip(moved));
        Assert.True(store.Snapshot().ContainsKey(moved));
        Assert.False(store.Snapshot().ContainsKey(media));
    }

    [Fact]
    public void A_deleted_video_leaves_the_list_after_30_days()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-gone").FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "v");
        var other = Path.Combine(dir, "Other.mkv"); File.WriteAllText(other, "w");
        var store = new FailureStore(Directory.CreateTempSubdirectory("asubz-gone-state").FullName);
        store.RecordPermanent(media, "there is no speech in it");
        store.RecordPermanent(other, "there is no speech in it");
        File.Delete(media);
        var t = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        store.NoteMoved(t);
        Assert.Equal(t, store.Snapshot()[media].GoneSinceUtc);
        store.NoteMoved(t.AddDays(29));
        Assert.True(store.Snapshot().ContainsKey(media));
        store.NoteMoved(t.AddDays(31));
        Assert.False(store.Snapshot().ContainsKey(media));
        Assert.True(store.Snapshot().ContainsKey(other));   // still there: kept
        Assert.Null(store.Snapshot()[other].GoneSinceUtc);
    }
}
