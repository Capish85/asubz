using System.Diagnostics;
using System.Text.Json;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;
using Xunit.Abstractions;

/// <summary>Burned-in subtitle benchmark, run by hand: the unsure stretches of ASUBZ_BURNED_WORDS (a word list written by
/// <see cref="AccuracyBench"/>) are read from the frames of ASUBZ_BURNED_VIDEO; the lines found are printed.</summary>
public class BurnedInBench(ITestOutputHelper output)
{
    [EnvFact("ASUBZ_OCR_DIR", "ASUBZ_BURNED_VIDEO", "ASUBZ_BURNED_WORDS")]
    public async Task Read_burned_in_lines()
    {
        var words = JsonSerializer.Deserialize<JsonElement[][]>(File.ReadAllText(Environment.GetEnvironmentVariable("ASUBZ_BURNED_WORDS")!))!
            .Select(w => new Word(w[0].GetDouble(), w[1].GetDouble(), w[2].GetString()!, 1, w[3].GetDouble())).ToList();
        var windows = BurnedIn.Merge(BurnedIn.Unsure(words));
        using var reader = new ScreenText(Environment.GetEnvironmentVariable("ASUBZ_OCR_DIR")!, 4);
        var sw = Stopwatch.StartNew();
        var seen = await BurnedIn.ReadAsync("ffmpeg", Environment.GetEnvironmentVariable("ASUBZ_BURNED_VIDEO")!, 1920, 1080, windows, reader, CancellationToken.None);
        var lines = BurnedIn.Lines(seen);
        output.WriteLine($"{windows.Count} windows ({windows.Sum(w => w.B - w.A):F0} s), {seen.Count} frames with text, {lines.Count} lines in {sw.Elapsed.TotalSeconds:F0} s");
        foreach (var c in lines) output.WriteLine($"{TimeSpan.FromSeconds(c.Start):h\\:mm\\:ss\\.f}-{TimeSpan.FromSeconds(c.End):mm\\:ss\\.f}  {c.Text}");
        var kept = BurnedIn.DropCovered(words, lines);
        output.WriteLine($"words dropped as covered: {words.Count - kept.Count}");
    }
}
