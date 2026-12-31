using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 303: an entry of null in any of the saved state files is dropped on loading; it threw at the first
/// look at it (a fuzz of the state files found it; truncated and garbled files were already handled).</summary>
public class NullStateEntryTests
{
    [Theory]
    [InlineData("generated.json")]
    [InlineData("moved.json")]
    [InlineData("failures.json")]
    [InlineData("quality.json")]
    [InlineData("quality-gone.json")]
    public void A_null_entry_is_dropped(string file)
    {
        var dir = Directory.CreateTempSubdirectory("asubz-null").FullName;
        var media = Path.Combine(dir, "a.mkv"); File.WriteAllText(media, "v");
        var sub = Path.Combine(dir, "a.sv.asubz.srt"); File.WriteAllText(sub, "x");
        var state = Directory.CreateTempSubdirectory("asubz-null-state").FullName;
        File.WriteAllText(Path.Combine(state, file), $"{{\"{media.Replace("\\", "\\\\")}\": null, \"other\": null}}");

        var g = new GeneratedStore(state);
        foreach (var (p, _) in g.Snapshot()) g.Check(p, verify: true);
        g.CleanOrphans();
        g.Record(sub, media, "sv", "x");
        Assert.Equal(GeneratedStore.State.Current, g.Check(sub));
        var q = new QualityStore(state);
        q.ForgetGone(); q.Moved(media, media + "2");
        q.Set(media, new QualityStore.Entry { Name = "A" });
        Assert.Single(q.Snapshot());
        var f = new FailureStore(state, "1.0.0.0");
        Assert.False(f.ShouldSkip(media));
        f.NoteMoved();
        f.RecordFailure(media, "e");
        Assert.Single(f.Snapshot());
    }
}
