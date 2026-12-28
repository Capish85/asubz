using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.TV;
using Xunit;

/// <summary>Run 240: "Make again" on a show began with a special.</summary>
public class RemakeOrderTests
{
    [Fact]
    public void A_show_starts_at_its_first_episode_and_ends_with_specials()
    {
        Episode E(int s, int e) => new() { ParentIndexNumber = s, IndexNumber = e, Path = $"/tv/S{s}E{e}.mkv" };
        var order = AutoProcessor.ShowOrder(new[] { E(2, 1), E(0, 1), E(1, 2), E(1, 1) }).Select(i => i.Path);
        Assert.Equal(new[] { "/tv/S1E1.mkv", "/tv/S1E2.mkv", "/tv/S2E1.mkv", "/tv/S0E1.mkv" }, order);
    }
}
