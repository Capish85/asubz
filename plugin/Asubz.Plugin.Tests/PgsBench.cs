using System.Diagnostics;
using Asubz.Plugin.Local;
using Xunit;
using Xunit.Abstractions;

/// <summary>Image-subtitle benchmark, run by hand: reads ASUBZ_PGS_SUP and compares the words with ASUBZ_PGS_SRT.</summary>
public class PgsBench(ITestOutputHelper output)
{
    [EnvFact("ASUBZ_OCR_DIR", "ASUBZ_PGS_SUP", "ASUBZ_PGS_SRT")]
    public void Read_image_subtitles()
    {
        var sw = Stopwatch.StartNew();
        var pics = Pgs.Read(File.ReadAllBytes(Environment.GetEnvironmentVariable("ASUBZ_PGS_SUP")!));
        output.WriteLine($"{pics.Count} pictures parsed in {sw.Elapsed.TotalSeconds:F1} s");
        using var reader = new ScreenText(Environment.GetEnvironmentVariable("ASUBZ_OCR_DIR")!, 4);
        sw.Restart();
        var cues = ImageSubtitles.Read(pics, reader, CancellationToken.None);
        output.WriteLine($"{cues.Count} cues read in {sw.Elapsed.TotalSeconds:F0} s");
        static string N(string w) => new(w.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var refCues = Srt.Read(File.ReadAllText(Environment.GetEnvironmentVariable("ASUBZ_PGS_SRT")!));
        int found = 0, total = 0, timed = 0;
        foreach (var r in refCues)
        {
            var near = cues.Where(c => c.Start < r.End + 0.5 && r.Start < c.End + 0.5).ToList();
            var got = near.SelectMany(c => c.Text.Split(' ', '\n')).Select(N).ToHashSet();
            var ws = r.Text.Replace("<i>", "").Replace("</i>", "").Split(' ', '\n').Select(N).Where(w => w.Length > 0).ToList();
            total += ws.Count; found += ws.Count(got.Contains);
            if (near.Any(c => Math.Abs(c.Start - r.Start) < 0.15)) timed++;
        }
        output.WriteLine($"words of the text track found: {found}/{total} = {100.0 * found / total:F1}%; cues starting within 0.15 s: {timed}/{refCues.Count}");
        foreach (var c in cues.Take(25)) output.WriteLine($"{TimeSpan.FromSeconds(c.Start):h\\:mm\\:ss\\.ff}  {c.Text.Replace('\n', '|')}");
    }
}
