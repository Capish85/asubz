using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 236: a skip remembered the subtitle files Jellyfin listed; it lists a VobSub pair's .sub, not its .idx, so
/// the folder (both) never matched and the skip was lifted on every run.</summary>
public class VobSubSidecarTests
{
    [Fact]
    public void A_vobsub_pair_matches_what_jellyfin_lists()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-vob").FullName;
        try
        {
            var video = Path.Combine(dir, "Film.mkv");
            File.WriteAllText(video, "v");
            File.WriteAllText(Path.Combine(dir, "Film.sub"), "s");
            File.WriteAllText(Path.Combine(dir, "Film.idx"), "i");
            Assert.Equal(FailureStore.Sidecars(video), FailureStore.Sidecars(video, new[] { Path.Combine(dir, "Film.sub") }));
            Assert.Equal("Film.sub:1", FailureStore.Sidecars(video));
        }
        finally { Directory.Delete(dir, true); }
    }
}
