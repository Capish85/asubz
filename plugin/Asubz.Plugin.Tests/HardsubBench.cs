using System.Diagnostics;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;
using Xunit.Abstractions;

/// <summary>Hardsub probe, run by hand: the 40-frame probe on each video in ASUBZ_HARDSUB_VIDEOS (separated by |, each
/// "seconds*path").</summary>
public class HardsubBench(ITestOutputHelper output)
{
    [EnvFact("ASUBZ_OCR_DIR", "ASUBZ_HARDSUB_VIDEOS")]
    public async Task Probe_for_hardsubs()
    {
        using var reader = new ScreenText(Environment.GetEnvironmentVariable("ASUBZ_OCR_DIR")!, 4);
        foreach (var v in Environment.GetEnvironmentVariable("ASUBZ_HARDSUB_VIDEOS")!.Split('|'))
        {
            var (sec, path) = (double.Parse(v.Split('*')[0]), v.Split('*')[1]);
            var sw = Stopwatch.StartNew();
            var seen = await BurnedIn.ReadAsync("ffmpeg", path, 1920, 1080, BurnedIn.ProbeTimes(sec).Select(t => (t, t + 0.4)).ToList(), reader, CancellationToken.None);
            if (BurnedIn.HardsubHits(seen) >= 40 * BurnedIn.HardsubMinShare && Environment.GetEnvironmentVariable("ASUBZ_HARDSUB_SRT") is { } srt)
            {
                sw.Restart();
                var lines = BurnedIn.Lines(await BurnedIn.ReadAsync("ffmpeg", path, 1920, 1080, BurnedIn.Merge(new[] { (0.0, sec) }, pad: 0, max: sec + 1), reader, CancellationToken.None));
                var want = Srt.Read(File.ReadAllText(srt));
                var same = want.Count(w => lines.Any(l => l.Start < w.End && w.Start < l.End && BurnedIn.Same(l.Text.TrimEnd('.'), w.Text.Replace("\n", " ").TrimEnd('.'))));
                foreach (var w in want.Where(w => !lines.Any(l => l.Start < w.End && w.Start < l.End && BurnedIn.Same(l.Text.TrimEnd('.'), w.Text.Replace("\n", " ").TrimEnd('.')))).Take(12))
                    output.WriteLine($"  want {w.Start:F1} {w.Text.Replace('\n', '|')}  //  got {string.Join(" # ", lines.Where(l => l.Start < w.End + 1 && w.Start - 1 < l.End).Select(l => $"{l.Start:F1} {l.Text}"))}");
                output.WriteLine($"  whole read: {lines.Count} lines in {sw.Elapsed.TotalSeconds:F0} s; {same} of {want.Count} burned lines read at their time");
            }
            output.WriteLine($"{Path.GetFileName(path)}: {BurnedIn.HardsubHits(seen)} of 40 hits in {sw.Elapsed.TotalSeconds:F0} s; English share {BurnedIn.EnglishShare(seen.Select(s => s.Text)):F2}; e.g. {string.Join(" | ", seen.Take(4).Select(s => s.Text))}");
        }
    }
}
