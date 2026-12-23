using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;
using Xunit.Abstractions;

/// <summary>Timing-check benchmark, run by hand: ASUBZ_SYNC_LIST names a file of "video|subtitle|audio stream|seconds"
/// lines. For each, the subtitle is checked as it is, shifted by +2.5 s and -1.7 s, and stretched as made for 25 fps.</summary>
public class SyncBench(ITestOutputHelper output)
{
    [EnvFact("ASUBZ_SYNC_LIST")]
    public async Task Estimate_on_real_videos()
    {
        var ffmpeg = Environment.GetEnvironmentVariable("ASUBZ_FFMPEG") ?? @"C:\Program Files\ffmpeg\bin\ffmpeg.exe";
        var asm = typeof(LocalTranscriber).Assembly;
        using var st = asm.GetManifestResourceStream(asm.GetManifestResourceNames().First(x => x.EndsWith(".silero_vad_v6.onnx")))!;
        using var ms = new MemoryStream(); st.CopyTo(ms);
        using var vad = new SileroVad(ms.ToArray());
        foreach (var line in File.ReadAllLines(Environment.GetEnvironmentVariable("ASUBZ_SYNC_LIST")!).Where(l => l.Contains('|')))
        {
            var f = line.Split('|');
            var samples = await SubtitleSync.SamplesAsync(ffmpeg, Path.GetTempPath(), f[0], int.Parse(f[2]), 2, double.Parse(f[3], System.Globalization.CultureInfo.InvariantCulture), vad, CancellationToken.None);
            var cues = Srt.Read(File.ReadAllText(f[1])).Select(c => new Cue(c.Start, c.End, EnglishText.Clean(c.Text))).Where(c => c.Text.Length > 0).ToList();
            var dur = double.Parse(f[3], System.Globalization.CultureInfo.InvariantCulture);
            foreach (var (name, shift, ratio) in new[] { ("as is", 0.0, 1.0), ("+2.5 s", 2.5, 1.0), ("-1.7 s", -1.7, 1.0), ("25 fps", 0.0, 23.976 / 25) })
            {
                var moved = cues.Select(c => new Cue(c.Start * ratio + shift, c.End * ratio + shift, c.Text)).ToList();
                var r = SubtitleSync.Estimate(moved, samples);
                output.WriteLine($"{Path.GetFileName(f[0])[..Math.Min(40, Path.GetFileName(f[0]).Length)],-40} {name,-7} -> shift {r.Shift,6:F2} ratio {r.Ratio:F4} fit {r.Fit:F3} before {r.Before:F3} agree {r.Agree:F2} apply {SubtitleSync.Worth(r, dur)}");
            }
        }
    }
}
