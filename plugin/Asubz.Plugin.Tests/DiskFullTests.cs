using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 261: a full disk counted against the video, and after three nights it was skipped as if broken.</summary>
public class DiskFullTests
{
    [Fact]
    public void A_full_disk_is_told_apart_from_a_broken_video()
    {
        Assert.True(SubtitleGenerator.DiskFull(new IOException("There is not enough space on the disk.", unchecked((int)0x80070070))));
        Assert.True(SubtitleGenerator.DiskFull(new IOException("x", unchecked((int)0x80070027))));
        Assert.True(SubtitleGenerator.DiskFull(new InvalidOperationException("ffmpeg failed (1): out.wav: No space left on device")));
        Assert.True(SubtitleGenerator.DiskFull(new InvalidOperationException("wrap", new IOException("x", unchecked((int)0x80070070)))));
        if (!OperatingSystem.IsWindows()) Assert.True(SubtitleGenerator.DiskFull(new IOException("x", 28)));
        Assert.False(SubtitleGenerator.DiskFull(new IOException("The process cannot access the file", unchecked((int)0x80070020))));
        Assert.False(SubtitleGenerator.DiskFull(new InvalidOperationException("ffmpeg failed (1): Invalid data found when processing input")));
        Assert.False(SubtitleGenerator.DiskFull(null));
    }
}
