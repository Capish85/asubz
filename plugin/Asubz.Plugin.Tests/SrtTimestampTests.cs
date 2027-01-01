using Asubz.Plugin.Local;
using Xunit;

public class SrtTimestampTests
{
    [Fact]   // run 337: a time before the start came out as "00:00:00,-200"
    public void A_time_before_the_start_is_written_as_zero_and_a_line_wholly_before_it_is_left_out()
    {
        Assert.Equal("00:00:00,000", Srt.Timestamp(-0.2));
        var srt = Srt.Write(new[] { new Cue(-3, -1, "gone"), new Cue(-0.5, 2, "kept"), new Cue(3, 4, "next") });
        Assert.DoesNotContain("-", srt.Replace(" --> ", ""));
        Assert.DoesNotContain("gone", srt);
        Assert.StartsWith("1\n00:00:00,000 --> 00:00:02,000\nkept\n", srt);
    }
}
