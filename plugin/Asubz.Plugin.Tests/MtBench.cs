using System.Diagnostics;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit.Abstractions;

namespace Asubz.Plugin.Tests;

/// <summary>Hand-run: translates .bench/mt/*.en.srt with the model in ASUBZ_MT_DIR (target token ASUBZ_MT_TARGET) and
/// writes *.{ASUBZ_MT_TAG}.srt beside them, for scoring against the human translations there.</summary>
public class MtBench(ITestOutputHelper log)
{
    [EnvFact("ASUBZ_MT_DIR", "ASUBZ_MT_TAG")]
    public void Translate_bench_episodes()
    {
        var dir = Environment.GetEnvironmentVariable("ASUBZ_MT_DIR")!;
        var tag = Environment.GetEnvironmentVariable("ASUBZ_MT_TAG")!;
        var bench = Environment.GetEnvironmentVariable("ASUBZ_MT_BENCH") ?? Path.GetFullPath("../../../../../.bench/mt");
        using var mt = new OpusMt(dir, 6, Environment.GetEnvironmentVariable("ASUBZ_MT_TARGET") is { Length: > 0 } t ? t : null);
        foreach (var en in Directory.GetFiles(bench, "*.en.srt"))
        {
            var cues = Srt.Read(File.ReadAllText(en)).Select(c => new Cue(c.Start, c.End, EnglishText.Clean(c.Text))).Where(c => c.Text.Length > 0).ToList();
            var sw = Stopwatch.StartNew();
            var outCues = CueTranslator.Translate(cues, texts => OpusMtTranslator.TranslateAll(mt, texts, 8, CancellationToken.None));
            File.WriteAllText(en.Replace(".en.srt", $".{tag}.srt"), Srt.Write(outCues));
            log.WriteLine($"{Path.GetFileName(en)}: {cues.Count} cues in {sw.Elapsed.TotalSeconds:F0} s");
        }
    }
}
