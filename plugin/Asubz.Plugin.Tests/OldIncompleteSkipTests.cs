using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 271: videos set aside for good as incomplete before run 270 get one try after an update.</summary>
public class OldIncompleteSkipTests
{
    [Fact]
    public void An_old_incomplete_skip_is_tried_once_after_an_update()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-oldcut").FullName;
        var media = Path.Combine(dir, "Ep.mkv"); File.WriteAllText(media, "v");
        var state = Directory.CreateTempSubdirectory("asubz-oldcut-state").FullName;
        const string cut = "the file looks incomplete: 6:56 of audio in a 0:42:30 video";
        new FailureStore(state, "0.6.3.0").RecordPermanent(media, cut);
        Assert.True(new FailureStore(state, "0.6.3.0").ShouldSkip(media));   // same version: still set aside

        var now = new FailureStore(state, "0.6.5.0");
        Assert.False(now.ShouldSkip(media));   // updated: one more try
        now.RecordFailure(media, cut);         // cut off for real
        Assert.True(now.ShouldSkip(media));
        Assert.False(now.Snapshot()[media].Permanent);

        // other permanent skips stay as they were
        var other = Path.Combine(dir, "Silent.mkv"); File.WriteAllText(other, "s");
        new FailureStore(state, "0.6.3.0").RecordPermanent(other, "there is no speech in it");
        Assert.True(new FailureStore(state, "0.6.5.0").ShouldSkip(other));
    }
}
