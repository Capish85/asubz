using System.Diagnostics;
using System.Text.Json;
using Asubz.Plugin.Local;
using Xunit;
using Xunit.Abstractions;

/// <summary>Pure C# pieces (always run) and an end-to-end run of the in-plugin Parakeet pipeline.
/// The end-to-end test needs ASUBZ_PARAKEET_DIR (model folder) and ASUBZ_PARITY_WAVS (';'-separated 16 kHz WAVs);
/// it writes &lt;wav&gt;.cs.json / .cs.srt into ASUBZ_PARITY_OUT for comparison with the Python engine.</summary>
public class LocalParityTests
{
    private readonly ITestOutputHelper _out;
    public LocalParityTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void Cue_builder_matches_python_rules()
    {
        var words = new List<Word>
        {
            new(1.00, 1.30, "Hello"), new(1.35, 1.80, "there."),
            new(3.50, 3.80, "How"), new(3.85, 4.00, "are"), new(4.05, 4.40, "you?"),
        };
        var cues = CueBuilder.Build(words);
        Assert.Equal(2, cues.Count);
        Assert.Equal("Hello there.", cues[0].Text);
        Assert.Equal(0.80, cues[0].Start, 3);              // LEAD 0.20 (run 35)
        Assert.Equal(1.92, cues[0].End, 3);                // speech end + TAIL_MIN 0.12 (MIN_DUR from 0.80 ends sooner)
        Assert.Equal(3.30, cues[1].Start, 3);
        Assert.Equal(4.52, cues[1].End, 3);
        Assert.Equal("one two three four five six seven\neight nine ten eleven twelve",
            CueBuilder.Wrap("one two three four five six seven eight nine ten eleven twelve"));
    }

    [Fact]
    public void Srt_drops_empty_cues_and_formats_times()
    {
        var srt = Srt.Write(new[] { new Cue(0, 1.0005, "A"), new Cue(2, 3, "  "), new Cue(3661.5, 3662, "B\nC") });
        Assert.Equal("1\n00:00:00,000 --> 00:00:01,000\nA\n\n2\n01:01:01,500 --> 01:01:02,000\nB\nC\n", srt);
    }

    /// <summary>ONNX Runtime must load from runtimes/&lt;rid&gt;/native next to the plugin dll (how the release zip is laid
    /// out), and the bundled VAD must run. Runs on every platform CI uses.</summary>
    [Fact]
    public void Onnx_runtime_loads_from_the_plugin_folder_and_vad_runs()
    {
        Assert.NotNull(NativeLoader.NativePath());
        var asm = typeof(LocalTranscriber).Assembly;
        var res = asm.GetManifestResourceNames().Single(n => n.EndsWith("silero_vad_v6.onnx"));
        using var s = asm.GetManifestResourceStream(res)!; using var ms = new MemoryStream(); s.CopyTo(ms);
        using var vad = new SileroVad(ms.ToArray());
        var silence = new short[16000 * 3];
        var probs = vad.Probabilities(silence, CancellationToken.None);
        Assert.Equal(silence.Length / 512 + 1, probs.Length);
        Assert.Empty(SileroVad.SpeechTimestamps(probs, silence.Length, threshold: 0.3f, minSpeechMs: 250, minSilenceMs: 250, speechPadMs: 150));
        var o = new TranscribeOptions();   // the shipped threshold finds nothing in silence either
        Assert.Empty(SileroVad.SpeechTimestamps(probs, silence.Length, threshold: o.VadThreshold, minSpeechMs: o.MinSpeechMs, minSilenceMs: o.MinSilenceMs, speechPadMs: o.SpeechPadMs));
    }

    [Fact]
    public void Regions_merge_and_split()
    {
        var r = LocalTranscriber.Regions(new[] { (0, 16000), (20000, 32000), (16000 * 10, 16000 * 11), (16000 * 20, 16000 * 130) });
        Assert.Equal((0.0, 2.0), r[0]);                    // merged across a 0.25 s gap
        Assert.Equal((10.0, 11.0), r[1]);
        Assert.Equal(3, r.Count - 2);                      // 110 s of unbroken speech → 3 parts of ≤ 50 s
        Assert.True(r.Skip(2).All(x => x.B - x.A <= 50.0 + 1e-9));
    }

    /// <summary>Same words in → byte-identical SRT out. Needs ASUBZ_PARITY_OUT with py_*.json/.srt from the Python engine.</summary>
    [EnvFact("ASUBZ_PARITY_OUT")]
    public void Cue_builder_identical_to_python_on_real_words()
    {
        var dir = Environment.GetEnvironmentVariable("ASUBZ_PARITY_OUT");
        if (dir is null || !Directory.Exists(dir)) return;
        foreach (var json in Directory.GetFiles(dir, "py_*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(json));
            var words = doc.RootElement.GetProperty("words").EnumerateArray()
                .Select(w => new Word(w[0].GetDouble(), w[1].GetDouble(), w[2].GetString()!)).ToList();
            var expected = File.ReadAllText(Path.ChangeExtension(json, ".srt")).Replace("\r\n", "\n");
            Assert.Equal(expected, Srt.Write(CueBuilder.Build(words)));
        }
    }

    [EnvFact("ASUBZ_PARAKEET_DIR", "ASUBZ_PARITY_WAVS")]
    public void End_to_end_on_benchmark_audio()
    {
        var dir = Environment.GetEnvironmentVariable("ASUBZ_PARAKEET_DIR");
        var wavs = Environment.GetEnvironmentVariable("ASUBZ_PARITY_WAVS");
        if (dir is null || wavs is null) return;   // set ASUBZ_PARAKEET_DIR and ASUBZ_PARITY_WAVS to run
        var outDir = Environment.GetEnvironmentVariable("ASUBZ_PARITY_OUT") ?? Path.GetTempPath();
        using var tr = new LocalTranscriber(dir!, Math.Max(1, Environment.ProcessorCount / 2));
        foreach (var wav in wavs!.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pcm = Wav.ReadMono16k(wav);
            var sw = Stopwatch.StartNew();
            var words = tr.TranscribeWords(pcm, null, CancellationToken.None);
            sw.Stop();
            var secs = pcm.Length / 16000.0;
            _out.WriteLine($"{Path.GetFileName(wav)}: {words.Count} words, {sw.Elapsed.TotalSeconds:F1} s for {secs:F0} s audio ({secs / sw.Elapsed.TotalSeconds:F1}x real time, {Math.Max(1, Environment.ProcessorCount / 2)} threads)");
            var stem = Path.Combine(outDir, Path.GetFileNameWithoutExtension(wav));
            File.WriteAllText(stem + ".cs.json", JsonSerializer.Serialize(words.Select(w => new object[] { w.Start, w.End, w.Text })));
            File.WriteAllText(stem + ".cs.srt", Srt.Write(CueBuilder.Build(words)));
            Assert.NotEmpty(words);
        }
    }
}
