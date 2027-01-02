using Asubz.Plugin.Services;
using Xunit;

public class StoreSaveTests
{
    [Fact]   // run 350: a value JSON can't hold threw out of the save, through the video just made
    public void A_value_json_cannot_hold_leaves_the_entry_in_memory_and_the_file_as_it_was()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-store").FullName;
        try
        {
            var q = new QualityStore(dir);
            q.Set("/m/a.mkv", new QualityStore.Entry { Name = "A", UnsureShare = 0.05, WhenUtc = DateTime.UtcNow });
            var before = File.ReadAllText(Path.Combine(dir, "quality.json"));
            q.Set("/m/b.mkv", new QualityStore.Entry { Name = "B", UnsureShare = double.NaN, WhenUtc = DateTime.UtcNow });   // no throw
            Assert.True(q.Snapshot().ContainsKey("/m/b.mkv"));
            Assert.Equal(before, File.ReadAllText(Path.Combine(dir, "quality.json")));
            Assert.False(File.Exists(Path.Combine(dir, "quality.json.tmp")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
