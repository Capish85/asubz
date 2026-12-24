using System.Diagnostics;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;
using Xunit.Abstractions;

namespace Asubz.Plugin.Tests;

/// <summary>Hand-run: a non-English clip transcribed with the multilingual Parakeet (ASUBZ_V3_DIR) and translated to
/// English with the Opus-MT model in ASUBZ_MT_TO_EN; writes clip.v3.srt and clip.v3-en.srt beside ASUBZ_V3_WAV.</summary>
public class MultilingualBench(ITestOutputHelper log)
{
    [EnvFact("ASUBZ_V3_DIR", "ASUBZ_V3_WAV", "ASUBZ_MT_TO_EN")]
    public void Transcribe_and_translate()
    {
        var wav = Environment.GetEnvironmentVariable("ASUBZ_V3_WAV")!;
        var pcm = Wav.ReadDialogue16k(wav, out _);
        var sw = Stopwatch.StartNew();
        using var tr = new LocalTranscriber(Environment.GetEnvironmentVariable("ASUBZ_V3_DIR")!, 6);
        var words = tr.TranscribeWords(pcm, null, CancellationToken.None);
        var cues = CueBuilder.Build(words);
        log.WriteLine($"{pcm.Length / 16000} s transcribed in {sw.Elapsed.TotalSeconds:F0} s: {words.Count} words, confidence {tr.LastConfidence:F3}, foreign {tr.LastForeignScore:F2}");
        var stem = Path.ChangeExtension(wav, null);
        File.WriteAllText(stem + ".v3.srt", Srt.Write(cues));
        sw.Restart();
        using var mt = new OpusMt(Environment.GetEnvironmentVariable("ASUBZ_MT_TO_EN")!, 6);
        File.WriteAllText(stem + ".v3-en.srt", Srt.Write(CueTranslator.Translate(cues, t => OpusMtTranslator.TranslateAll(mt, t, 8, CancellationToken.None))));
        if (File.Exists(stem + ".sv.srt"))
        {
            var official = Srt.Read(File.ReadAllText(stem + ".sv.srt")).Where(c => c.Start < pcm.Length / 16000.0).Select(c => new Cue(c.Start, c.End, EnglishText.Clean(c.Text))).Where(c => c.Text.Length > 0).ToList();
            File.WriteAllText(stem + ".off-en.srt", Srt.Write(CueTranslator.Translate(official, t => OpusMtTranslator.TranslateAll(mt, t, 8, CancellationToken.None))));
        }
        log.WriteLine($"translated in {sw.Elapsed.TotalSeconds:F0} s");
    }
}
