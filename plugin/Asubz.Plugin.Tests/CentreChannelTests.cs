using System.Diagnostics;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>Surround audio: the recogniser hears the centre channel alone (run 33), unless the centre is silent.</summary>
public class CentreChannelTests
{
    private static async Task<(short[] Pcm, string Source)> Extract(string layout, string channels, int? told = null)
    {
        var dir = Directory.CreateTempSubdirectory("asubz-centre").FullName;
        var src = Path.Combine(dir, "in.mka");
        var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-v", "error", "-y", "-f", "lavfi", "-i", $"aevalsrc={channels}:c={layout}:d=2:s=48000", "-c:a", "pcm_s16le", src })
            psi.ArgumentList.Add(a);
        using (var p = Process.Start(psi)!) { var err = p.StandardError.ReadToEnd(); p.WaitForExit(); Assert.True(p.ExitCode == 0, err); }
        var wav = Path.Combine(dir, "out.wav");
        var n = told ?? channels.Split('|').Length;   // told: what Jellyfin says, which can be wrong
        await new AudioExtractor("ffmpeg", NullLogger.Instance).ExtractAsync(src, 0, n, wav, CancellationToken.None);
        var pcm = Wav.ReadDialogue16k(wav, out var source);
        return (pcm, source);
    }

    private static double Rms(short[] x) => Math.Sqrt(x.Average(v => (double)v * v));

    [FfmpegFact]
    public async Task Five_one_gives_the_centre_channel_alone()
    {
        // FL FR FC LFE BL BR: "speech" (300 Hz) in the centre, loud "music" (2 kHz) in the front pair
        const string s = "0.1*sin(2*PI*300*t)", m = "0.5*sin(2*PI*2000*t)";
        var (pcm, source) = await Extract("5.1", $"{m}|{m}|{s}|0|0|0");
        Assert.Equal("centre channel", source);
        Assert.InRange(pcm.Length, 31000, 33000);
        Assert.InRange(Rms(pcm) / 32768, 0.06, 0.08);   // 0.1 sine → RMS 0.071: the music is gone
    }

    [FfmpegFact]
    public async Task A_layout_without_centre_falls_back_to_the_front_mix()
    {
        const string m = "0.3*sin(2*PI*300*t)";
        var (pcm, source) = await Extract("quad", $"{m}|{m}|0|0");
        Assert.StartsWith("centre + front mix", source);
        Assert.InRange(Rms(pcm) / 32768, 0.19, 0.23);   // 0.5·FL + 0.5·FR = 0.3 sine → RMS 0.21
    }

    [FfmpegFact]
    public async Task Two_one_without_a_centre_falls_back_to_the_front_mix()
    {
        const string m = "0.3*sin(2*PI*300*t)";
        var (pcm, source) = await Extract("2.1", $"{m}|{m}|0.5*sin(2*PI*50*t)");
        Assert.StartsWith("centre + front mix", source);
        Assert.InRange(Rms(pcm) / 32768, 0.19, 0.23);   // the bass channel left out
    }

    [FfmpegFact]
    public async Task Stereo_that_Jellyfin_calls_six_channels_still_gives_the_speech()
    {
        // run 257: a wrong channel count picks the surround filters; the centre they ask for isn't there
        const string m = "0.3*sin(2*PI*300*t)";
        var (pcm, source) = await Extract("stereo", $"{m}|{m}", told: 6);
        Assert.StartsWith("centre + front mix", source);
        Assert.InRange(Rms(pcm) / 32768, 0.19, 0.23);
    }

    [FfmpegFact]
    public async Task Stereo_stays_mono_as_before()
    {
        var (_, source) = await Extract("stereo", "0.3*sin(2*PI*300*t)|0.3*sin(2*PI*300*t)");
        Assert.Equal("mono", source);
    }

    [Fact]
    public void Surround_goes_to_the_built_in_engine_as_two_tracks_and_to_the_gpu_engine_as_mono()
    {
        var w = AudioExtractor.BuildArgs("in.mkv", 1, 6, "out.wav");
        Assert.Contains(AudioExtractor.BuildSplitFilter(), w);
        Assert.Equal("2", w[w.ToList().IndexOf("-ac") + 1]);
        var f = AudioExtractor.BuildArgs("in.mkv", 1, 6, "out.flac");
        Assert.Equal("1", f[f.ToList().IndexOf("-ac") + 1]);
        var s = AudioExtractor.BuildArgs("in.mkv", 1, 2, "out.wav");
        Assert.Equal("1", s[s.ToList().IndexOf("-ac") + 1]);
    }
}
