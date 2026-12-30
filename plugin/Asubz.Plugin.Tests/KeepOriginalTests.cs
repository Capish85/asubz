using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 274: correcting a user's English .srt a second time overwrote the kept original.</summary>
public class KeepOriginalTests
{
    [Fact]
    public void The_true_original_is_kept_when_a_file_is_corrected_twice()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-orig").FullName;
        var srt = Path.Combine(dir, "Film.en.srt");
        const string first = "1\r\n00:00:10,000 --> 00:00:12,000\r\nHello.\r\n";
        File.WriteAllText(srt, first);
        Assert.True(SubtitleGenerator.RetimeInPlace(srt, new SubtitleSync.Result(-1.5, 1, 0.6, 0.4, 1, 6)));
        Assert.Contains("00:00:08,500", File.ReadAllText(srt));
        Assert.True(SubtitleGenerator.RetimeInPlace(srt, new SubtitleSync.Result(0.25, 1, 0.6, 0.4, 1, 6)));
        Assert.Contains("00:00:08,750", File.ReadAllText(srt));
        Assert.Equal(first, File.ReadAllText(SubtitleSync.OriginalPath(srt)));   // still the file as the user had it
        Assert.False(SubtitleGenerator.RetimeInPlace(srt, new SubtitleSync.Result(0, 1, 0.6, 0.6, 1, 6)));   // nothing to change
        Assert.False(File.Exists(srt + ".asubz-tmp"));

        // replaced by another file meanwhile: that one's original is kept, not the old file's
        const string other = "1\r\n00:00:20,000 --> 00:00:22,000\r\nA different file.\r\n";
        File.WriteAllText(srt, other);
        Assert.True(SubtitleGenerator.RetimeInPlace(srt, new SubtitleSync.Result(1, 1, 0.6, 0.4, 1, 6)));
        Assert.Equal(other, File.ReadAllText(SubtitleSync.OriginalPath(srt)));
    }
}
