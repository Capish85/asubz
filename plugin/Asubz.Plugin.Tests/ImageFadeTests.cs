using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 232: a fading Blu-ray subtitle gave its line once per fade step.</summary>
public class ImageFadeTests
{
    [Fact]
    public void A_line_read_from_each_step_of_a_fade_is_one_cue()
    {
        var cues = new List<Cue>
        {
            new(10.00, 10.04, "Where are you?"), new(10.04, 10.08, "Where are you?"), new(10.08, 12.50, "Where are you?"),
            new(12.50, 12.54, "Where are you?"),
            new(12.54, 14.00, "Here."),
            new(20.00, 21.00, "Here."),   // the same words later: their own cue
        };
        var got = ImageSubtitles.Merge(cues);
        Assert.Equal(3, got.Count);
        Assert.Equal((10.00, 12.54), (got[0].Start, got[0].End));
        Assert.Equal("Here.", got[1].Text);
        Assert.Equal(20.00, got[2].Start);
    }
}
