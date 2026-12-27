using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 213: reading an .srt that isn't ours.</summary>
public class SrtReadingTests
{
    [Fact]
    public void A_timing_line_with_other_digits_is_skipped_not_fatal()
    {
        // Arabic-Indic digits match \d in .NET, and int.Parse with the invariant culture refused them: the whole video failed
        var srt = "1\n00:00:01,000 --> 00:00:02,000\nHello.\n\n2\n٠٠:٠٠:٠٣,٠٠٠ --> ٠٠:٠٠:٠٤,٠٠٠\nOdd.\n\n3\n00:00:05,000 --> 00:00:06,000\nBye.\n";
        var cues = Srt.Read(srt);
        Assert.Equal(new[] { 1.0, 5.0 }, cues.Select(c => c.Start));
        Assert.Equal("Bye.", cues[1].Text);
    }

    [Fact]
    public void Cues_starting_together_keep_the_file_s_order()
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < 40; i++) sb.Append(i + 1).Append("\n00:00:").Append((i / 2).ToString("00")).Append(",000 --> 00:00:30,000\nLine ").Append(i).Append("\n\n");
        var cues = Srt.Read(sb.ToString());
        Assert.Equal(Enumerable.Range(0, 40).Select(i => $"Line {i}"), cues.Select(c => c.Text));
    }
}
