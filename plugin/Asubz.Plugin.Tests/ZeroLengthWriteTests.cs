using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 241: a line with no length (copied from the video's English subtitles) was written, the check then
/// called the file damaged, and every remake wrote it the same.</summary>
public class ZeroLengthWriteTests
{
    [Fact]
    public void Lines_with_no_length_are_not_written()
    {
        var srt = Srt.Write(new List<Cue> { new(1, 2, "Hello."), new(5, 5, "Gone."), new(7, 6.5, "Backwards."), new(8, 8.0002, "Too short."), new(9, 10, "Bye.") });
        Assert.Equal(new[] { "Hello.", "Bye." }, Srt.Read(srt).Select(c => c.Text));
        Assert.Null(SubtitleCheck.Problem(new GeneratedStore.Entry { WrittenUtc = DateTime.UtcNow }, srt));
        Assert.Contains("2\n00:00:09,000", srt);   // numbered without gaps
    }
}
