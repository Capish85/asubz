using System.Diagnostics;
using System.Text.Json;
using Asubz.Plugin.Local;
using Xunit;
using Xunit.Abstractions;

/// <summary>Word-accuracy benchmark, run by hand: transcribes every *.wav in ASUBZ_BENCH_DIR with the given
/// <see cref="TranscribeOptions"/> (JSON in ASUBZ_BENCH_OPTIONS, empty for the shipped defaults) and writes
/// &lt;clip&gt;.&lt;ASUBZ_BENCH_TAG&gt;.json (words with start, end, text) for scoring against official subtitles.</summary>
public class AccuracyBench(ITestOutputHelper output)
{
    [EnvFact("ASUBZ_PARAKEET_DIR", "ASUBZ_BENCH_DIR", "ASUBZ_BENCH_TAG")]
    public void Transcribe_benchmark_clips()
    {
        var dir = Environment.GetEnvironmentVariable("ASUBZ_BENCH_DIR")!;
        var tag = Environment.GetEnvironmentVariable("ASUBZ_BENCH_TAG")!;
        var json = Environment.GetEnvironmentVariable("ASUBZ_BENCH_OPTIONS");
        var opts = string.IsNullOrWhiteSpace(json) ? new TranscribeOptions() : JsonSerializer.Deserialize<TranscribeOptions>(json)!;
        var threads = int.TryParse(Environment.GetEnvironmentVariable("ASUBZ_BENCH_THREADS"), out var t) ? t : 6;
        using var tr = new LocalTranscriber(Environment.GetEnvironmentVariable("ASUBZ_PARAKEET_DIR")!, threads, opts);
        foreach (var wav in Directory.GetFiles(dir, "*.wav").Order())
        {
            var pcm = Wav.ReadMono16k(wav);
            if (Environment.GetEnvironmentVariable("ASUBZ_BENCH_DIAG") == "1")
            {
                byte[] Res(string n)
                {
                    var asm = typeof(LocalTranscriber).Assembly;
                    using var st = asm.GetManifestResourceStream(asm.GetManifestResourceNames().First(x => x.EndsWith("." + n)))!;
                    using var ms = new MemoryStream(); st.CopyTo(ms); return ms.ToArray();
                }
                using var vad = new SileroVad(Res("silero_vad_v6.onnx"));
                var pr = vad.Probabilities(pcm, CancellationToken.None);
                output.WriteLine($"{Path.GetFileName(wav)}: VAD max {pr.Max():F3}, windows over 0.3: {pr.Count(x => x > 0.3)}/{pr.Length}, " +
                    $"over 0.05: {pr.Count(x => x > 0.05)}; peak {pcm.Max(x => Math.Abs((int)x)) / 32768.0:F3}");
                using var asr = new ParakeetTdt(Environment.GetEnvironmentVariable("ASUBZ_PARAKEET_DIR")!, Res("nemo128.onnx"), threads);
                output.WriteLine("  whole clip, no VAD: " + asr.Recognize(pcm.Select(x => x / 32768f).ToArray()).Text);
                continue;
            }
            if (Environment.GetEnvironmentVariable("ASUBZ_BENCH_VADDUMP") == "1")
            {
                byte[] R(string n)
                {
                    var asm = typeof(LocalTranscriber).Assembly;
                    using var st = asm.GetManifestResourceStream(asm.GetManifestResourceNames().First(x => x.EndsWith("." + n)))!;
                    using var ms = new MemoryStream(); st.CopyTo(ms); return ms.ToArray();
                }
                using var v = new SileroVad(R("silero_vad_v6.onnx"));   // for tuning word filters offline
                File.WriteAllText(Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(wav)}.vad.json"),
                    JsonSerializer.Serialize(v.Probabilities(pcm, CancellationToken.None).Select(x => Math.Round(x, 3))));
            }
            // <clip>.roles.txt beside the clip: the cast's roles, one a line, for steering toward the names (NameBoost)
            var roles = Path.ChangeExtension(wav, ".roles.txt");
            var steered = tr.SetNames(File.Exists(roles) && Environment.GetEnvironmentVariable("ASUBZ_BENCH_NAMES") != "0"
                ? Names.ForBoost(File.ReadAllLines(roles)) : new List<(string, bool)>());
            if (steered > 0) output.WriteLine($"{Path.GetFileName(wav)}: steering toward {steered} names");
            var sw = Stopwatch.StartNew();
            var words = tr.TranscribeWords(pcm, null, CancellationToken.None);
            output.WriteLine($"{Path.GetFileName(wav)}: {words.Count} words in {sw.Elapsed.TotalSeconds:F0} s, confidence {tr.LastConfidence:F3}, holes filled {tr.LastHolesFilled}, foreign score {tr.LastForeignScore:F2}, non-Latin {tr.LastNonLatin:F3}");
            File.WriteAllText(Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(wav)}.{tag}.json"),
                JsonSerializer.Serialize(words.Select(w => new object[] { w.Start, w.End, w.Text, w.Prob })));
            // ASUBZ_BENCH_SONGS: CED tiny's model: the sung phrases it confirms (SongCheck), for the lyrics measurements
            if (Environment.GetEnvironmentVariable("ASUBZ_BENCH_SONGS") is { Length: > 0 } songModel)
            {
                using var check = new SongCheck(songModel, threads);
                var songs = check.Confirm(tr.LastSungPhrases, pcm, CancellationToken.None);
                output.WriteLine($"{Path.GetFileName(wav)}: {tr.LastSungPhrases.Count} sung-sounding phrases, {songs.Count} singing");
                File.WriteAllText(Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(wav)}.{tag}.songs.json"), JsonSerializer.Serialize(songs.Select(p => new[] { p.A, p.B })));
            }
        }
    }
}
