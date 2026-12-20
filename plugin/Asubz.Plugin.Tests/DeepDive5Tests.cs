using Asubz.Plugin.Services;
using Xunit;

/// <summary>Deep-dive run 5: GeneratedStore / FailureStore (offline shares, unwritable data folder, damaged files).</summary>
public class DeepDive5Tests
{
    private const string Srt = "1\n00:00:00,000 --> 00:00:01,000\nHi\n";

    [Fact]
    public void Offline_share_does_not_delete_metadata_folder_subtitles_or_forget_records()
    {
        var root = Directory.CreateTempSubdirectory("asubz-dd5").FullName;
        var share = Path.Combine(root, "nas");            // the mount point: empty while unmounted
        Directory.CreateDirectory(share);
        var media = Path.Combine(share, "Movies", "Film (2020)", "Film.mkv");   // not there: share offline
        var meta = Path.Combine(root, "metadata", "ab", "Film.en.srt");          // local disk
        Directory.CreateDirectory(Path.GetDirectoryName(meta)!);
        File.WriteAllText(meta, Srt);
        var store = new GeneratedStore(Path.Combine(root, "data"));
        store.Record(meta, media, "en", Srt);
        store.Record(Path.Combine(share, "Movies", "Film (2020)", "Film.sv.srt"), media, "sv", Srt);

        Assert.Equal(0, store.CleanOrphans());
        Assert.True(File.Exists(meta));
        Assert.Equal(2, store.Snapshot().Count);
    }

    [Fact]
    public void Deleted_video_in_a_reachable_folder_still_has_its_subtitles_cleaned()
    {
        var root = Directory.CreateTempSubdirectory("asubz-dd5").FullName;
        var folder = Path.Combine(root, "Movies", "Film (2020)");
        Directory.CreateDirectory(folder);
        var media = Path.Combine(folder, "Film.mkv");
        var sub = Path.Combine(folder, "Film.en.srt");
        File.WriteAllText(sub, Srt);
        var store = new GeneratedStore(Path.Combine(root, "data"));
        store.Record(sub, media, "en", Srt);   // the video file itself is gone, its folder is still there

        Assert.Equal(1, store.CleanOrphans());
        Assert.False(File.Exists(sub));
        Assert.Empty(store.Snapshot());
    }

    [Fact]
    public void Deleted_movie_folder_counts_as_gone_but_unmounted_share_does_not()
    {
        var root = Directory.CreateTempSubdirectory("asubz-dd5").FullName;
        var movies = Path.Combine(root, "Movies");
        Directory.CreateDirectory(Path.Combine(movies, "Other (2019)"));
        Assert.True(PathCompare.IsGone(Path.Combine(movies, "Film (2020)", "Film.mkv")));    // folder deleted, library still there

        var mount = Path.Combine(root, "mnt");
        Directory.CreateDirectory(mount);
        Assert.False(PathCompare.IsGone(Path.Combine(mount, "Film.mkv")));                   // empty mount point
        Assert.False(PathCompare.IsGone(Path.Combine(mount, "Movies", "Film (2020)", "Film.mkv")));
    }

    [Fact]
    public void Unwritable_data_folder_does_not_make_recording_throw()
    {
        var root = Directory.CreateTempSubdirectory("asubz-dd5").FullName;
        var store = new GeneratedStore(root);
        var failures = new FailureStore(root);
        // make every save fail: a folder sits where the temp file would be written
        Directory.CreateDirectory(Path.Combine(root, "generated.json.tmp"));
        Directory.CreateDirectory(Path.Combine(root, "failures.json.tmp"));
        var media = Path.Combine(root, "Film.mkv"); File.WriteAllText(media, "x");

        store.Record(Path.Combine(root, "Film.en.srt"), media, "en", Srt);
        failures.RecordFailure(media, "boom");
        Assert.True(store.IsOurs(Path.Combine(root, "Film.en.srt")));   // kept in memory
        Assert.False(failures.ShouldSkip(media));
    }

    [Fact]
    public void Damaged_state_file_is_kept_aside_not_overwritten()
    {
        var root = Directory.CreateTempSubdirectory("asubz-dd5").FullName;
        File.WriteAllText(Path.Combine(root, "generated.json"), "{ this is not json");
        var store = new GeneratedStore(root);
        Assert.Empty(store.Snapshot());
        Assert.Equal("{ this is not json", File.ReadAllText(Path.Combine(root, "generated.json.bad")));
    }

    [Fact]
    public void Failure_record_survives_while_the_file_is_unreachable()
    {
        var root = Directory.CreateTempSubdirectory("asubz-dd5").FullName;
        var media = Path.Combine(root, "Film.mkv"); File.WriteAllText(media, "x");
        var failures = new FailureStore(Path.Combine(root, "data"));
        failures.RecordPermanent(media, "audio is in 'swe'");
        var moved = media + ".away";
        File.Move(media, moved);   // share offline
        Assert.True(failures.ShouldSkip(media));
        File.Move(moved, media);   // back, unchanged
        Assert.True(failures.ShouldSkip(media));
    }
}
