using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 272: ffmpeg exits with success when reading the file failed partway.</summary>
public class ReadBrokeOffTests
{
    [Fact]
    public void A_read_that_failed_is_told_apart_from_damage_ffmpeg_skips()
    {
        Assert.Equal("[in#0/matroska,webm @ 0x1] Error during demuxing: Input/output error",
            AudioExtractor.ReadBrokeOff("[aac @ 0x2] noise\n[in#0/matroska,webm @ 0x1] Error during demuxing: Input/output error\n"));
        Assert.NotNull(AudioExtractor.ReadBrokeOff("\\\\nas\\x.mkv: I/O error"));
        Assert.NotNull(AudioExtractor.ReadBrokeOff("[tcp @ 0x3] Connection reset by peer"));
        Assert.Null(AudioExtractor.ReadBrokeOff("[in#0/matroska,webm @ 0x1] 0x00 at pos 379747 (0x5cb63) invalid as first byte of an EBML number"));
        Assert.Null(AudioExtractor.ReadBrokeOff("[aac @ 0x2] channel element 0.0 is not allocated"));
        Assert.Null(AudioExtractor.ReadBrokeOff("[in#0 @ 0x1] Error during demuxing: Invalid data found when processing input"));   // damage, read past
        Assert.Null(AudioExtractor.ReadBrokeOff(""));
        Assert.Null(AudioExtractor.ReadBrokeOff(null));
    }

    [FfmpegFact]
    public async Task A_damaged_but_whole_file_is_still_read()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-hole").FullName;
        var video = Path.Combine(dir, "v.mkv");
        var psi = new System.Diagnostics.ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-v", "error", "-y", "-f", "lavfi", "-i", "sine=440:d=60", "-c:a", "aac", video }) psi.ArgumentList.Add(a);
        using (var p = System.Diagnostics.Process.Start(psi)!) { p.StandardError.ReadToEnd(); p.WaitForExit(); }
        var b = File.ReadAllBytes(video);
        for (var i = b.Length / 3; i < b.Length / 3 + 3000; i++) b[i] = 0;   // a damaged stretch ffmpeg reads past
        File.WriteAllBytes(video, b);
        var wav = Path.Combine(dir, "a.wav");
        await new AudioExtractor("ffmpeg", Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).ExtractAsync(video, 0, 1, wav, CancellationToken.None);
        Assert.True(new FileInfo(wav).Length > 16000 * 2 * 40);
    }
}
