using System.Diagnostics;
using Asubz.Plugin.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>Deep-dive run 7: audio extraction (surround clipping) and language/track choice.</summary>
public class DeepDive7Tests
{
    [Theory]
    [InlineData("es-419", "es")] [InlineData("es-MX", "es")] [InlineData("en-US", "en")] [InlineData("en_GB", "en")]
    [InlineData("sv-SE", "sv")] [InlineData("English", "en")] [InlineData("Svenska", "sv")] [InlineData("Español", "es")]
    [InlineData("spa (Latin America)", "es")] [InlineData(" eng ", "en")]
    [InlineData("fr-CA", null)] [InlineData("enm", null)] [InlineData("-", null)] [InlineData("", null)]
    public void Region_tags_and_names_are_understood(string input, string? expected) =>
        Assert.Equal(expected, SubtitleNaming.Normalize(input));

    [Fact]
    public void An_existing_Latin_American_Spanish_subtitle_counts_as_Spanish()
    {
        var streams = new[] { new MediaBrowser.Model.Entities.MediaStream { Type = MediaBrowser.Model.Entities.MediaStreamType.Subtitle, Language = "es-419" } };
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { GenerateEnglish = false, GenerateSwedish = false, GenerateSpanish = true };
        Assert.Empty(SubtitleGenerator.Missing(streams, Path.Combine(Path.GetTempPath(), "nope", "Film.mkv"), cfg));
    }

    [Fact]
    public void An_en_US_track_is_picked_as_English_for_the_built_in_engine()
    {
        var dub = new AudioCandidate(1, "ger", 6, true, null, false);
        var orig = new AudioCandidate(2, "en-US", 6, false, null, false);
        Assert.Equal(2, StreamPicker.Pick(new[] { dub, orig }, "en")!.Index);
    }

    [Theory]
    [InlineData("English (Visually Impaired)")] [InlineData("Described Video")] [InlineData("Audiodescripción")] [InlineData("Syntolkat")]
    public void Audio_description_tracks_are_avoided(string title) =>
        Assert.True(StreamPicker.LooksLikeCommentary(new AudioCandidate(1, "eng", 2, false, title, false)));

    [Fact]
    public void Surround_filter_limits_before_resampling()
    {
        var f = AudioExtractor.BuildFilter(6);
        Assert.True(f.IndexOf("alimiter", StringComparison.Ordinal) > f.IndexOf("pan=", StringComparison.Ordinal));
        Assert.True(f.IndexOf("alimiter", StringComparison.Ordinal) < f.IndexOf("aresample", StringComparison.Ordinal));
        Assert.DoesNotContain("alimiter", AudioExtractor.BuildFilter(2));
    }

    [Fact]
    public async Task Loud_surround_audio_is_not_hard_clipped_and_keeps_its_length()
    {
        try { using var v = Process.Start(new ProcessStartInfo("ffmpeg", "-version") { RedirectStandardOutput = true, UseShellExecute = false })!; v.WaitForExit(); }
        catch (Exception) { return; }   // no ffmpeg here
        var dir = Directory.CreateTempSubdirectory("asubz-dd7").FullName;
        var src = Path.Combine(dir, "loud51.mka");
        var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-v", "error", "-y", "-f", "lavfi", "-i", "sine=f=440:d=3", "-filter_complex",
                     "[0]volume=7.7,pan=5.1|c0=c0|c1=c0|c2=c0|c3=c0|c4=c0|c5=c0", "-c:a", "flac", src }) psi.ArgumentList.Add(a);
        using (var p = Process.Start(psi)!) { await p.WaitForExitAsync(); Assert.Equal(0, p.ExitCode); }

        var wav = Path.Combine(dir, "out.wav");
        await new AudioExtractor("ffmpeg", NullLogger.Instance).ExtractAsync(src, 0, 6, wav, CancellationToken.None);
        var pcm = Asubz.Plugin.Local.Wav.ReadMono16k(wav);
        Assert.InRange(pcm.Length / 16000.0, 2.95, 3.05);
        var clipped = pcm.Count(s => s >= 32766 || s <= -32767);
        Assert.True(clipped < 10, $"{clipped} clipped samples");
        Assert.True(pcm.Max(s => Math.Abs((int)s)) > 25000);   // still loud: limited, not attenuated
    }
}
