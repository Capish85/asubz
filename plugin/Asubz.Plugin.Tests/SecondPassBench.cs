using System.Text.Json;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;
using Xunit.Abstractions;

/// <summary>Second pass, run by hand: official lines (ASUBZ_SP_REF) where the words of ASUBZ_SP_WORDS have nothing are
/// decoded again on their own from ASUBZ_SP_WAV with the model in ASUBZ_SP_MODEL; counts official words found.</summary>
public class SecondPassBench(ITestOutputHelper output)
{
    [EnvFact("ASUBZ_SP_REF", "ASUBZ_SP_WORDS", "ASUBZ_SP_WAV", "ASUBZ_SP_MODEL")]
    public void Lines_with_nothing_heard_decoded_alone()
    {
        static string N(string s) => new(s.Where(c => char.IsLetterOrDigit(c) || c == '\'').Select(char.ToLowerInvariant).ToArray());
        var refs = JsonSerializer.Deserialize<JsonElement[][]>(File.ReadAllText(Environment.GetEnvironmentVariable("ASUBZ_SP_REF")!))!
            .Select(r => (A: r[0].GetDouble(), B: r[1].GetDouble(), T: r[2].GetString()!)).ToList();
        var heard = JsonSerializer.Deserialize<JsonElement[][]>(File.ReadAllText(Environment.GetEnvironmentVariable("ASUBZ_SP_WORDS")!))!
            .Select(w => (A: w[0].GetDouble(), B: w[1].GetDouble())).ToList();
        var empty = refs.Where(r => !heard.Any(w => w.A < r.B && r.A < w.B)).ToList();
        var pcm = Wav.ReadMono16k(Environment.GetEnvironmentVariable("ASUBZ_SP_WAV")!);
        foreach (var (pad, penalty, vad) in new[] { (0.3, 0f, 0.15f), (0.3, 1f, 0.15f), (0.3, 0f, 0.05f), (0.8, 0f, 0.15f) })
        {
            using var tr = new LocalTranscriber(Environment.GetEnvironmentVariable("ASUBZ_SP_MODEL")!, 6, new TranscribeOptions { BlankPenalty = penalty, VadThreshold = vad });
            int found = 0, total = 0, extra = 0;
            foreach (var r in empty)
            {
                int s0 = Math.Max(0, (int)((r.A - pad) * 16000)), s1 = Math.Min(pcm.Length, (int)((r.B + pad) * 16000));
                var got = tr.TranscribeWords(pcm[s0..s1], null, CancellationToken.None).Select(w => N(w.Text)).Where(x => x.Length > 0).ToList();
                var want = r.T.Split(' ', '\n').Select(N).Where(x => x.Length > 0).ToList();
                total += want.Count;
                var left = got.ToList();
                found += want.Count(x => left.Remove(x));
                extra += left.Count;
            }
            output.WriteLine($"pad {pad} penalty {penalty} vad {vad}: {empty.Count} lines, {found} of {total} official words found, {extra} other words");
        }
    }

    /// <summary>The real second pass: VAD speech with no words (1 s or more) decoded alone; whole-film score.</summary>
    [EnvFact("ASUBZ_SP_REF", "ASUBZ_SP_WORDS", "ASUBZ_SP_WAV", "ASUBZ_SP_MODEL")]
    public void Wordless_speech_decoded_alone()
    {
        static string N(string s) => new(s.Where(c => char.IsLetterOrDigit(c) || c == '\'').Select(char.ToLowerInvariant).ToArray());
        var refs = JsonSerializer.Deserialize<JsonElement[][]>(File.ReadAllText(Environment.GetEnvironmentVariable("ASUBZ_SP_REF")!))!
            .Select(r => (A: r[0].GetDouble(), B: r[1].GetDouble(), T: r[2].GetString()!)).ToList();
        var words = JsonSerializer.Deserialize<JsonElement[][]>(File.ReadAllText(Environment.GetEnvironmentVariable("ASUBZ_SP_WORDS")!))!
            .Select(w => new Word(w[0].GetDouble(), w[1].GetDouble(), w[2].GetString()!, 1, w[3].GetDouble())).ToList();
        var pcm = Wav.ReadMono16k(Environment.GetEnvironmentVariable("ASUBZ_SP_WAV")!);
        var asm = typeof(SileroVad).Assembly;
        using var st = asm.GetManifestResourceStream(asm.GetManifestResourceNames().First(x => x.EndsWith(".silero_vad_v6.onnx")))!;
        using var ms = new MemoryStream(); st.CopyTo(ms);
        using var vad = new SileroVad(ms.ToArray());
        var speech = LocalTranscriber.Speech(vad.Probabilities(pcm, CancellationToken.None), pcm.Length);
        (int Hit, int Total) Score(List<Word> ws)
        {
            int hit = 0, tot = 0;
            foreach (var r in refs)
            {
                var got = ws.Where(w => w.Start > r.A - 0.5 && w.End < r.B + 0.5).Select(w => N(w.Text)).ToList();
                foreach (var x in r.T.Split(' ', '\n').Select(N).Where(x => x.Length > 0)) { tot++; if (got.Remove(x)) hit++; }
            }
            return (hit, tot);
        }
        var (h0, t0) = Score(words);
        output.WriteLine($"before: {h0} of {t0}, {words.Count} words");
        using var tr = new LocalTranscriber(Environment.GetEnvironmentVariable("ASUBZ_SP_MODEL")!, 6);
        foreach (var (minLen, minProb) in new[] { (1.0, 0.0), (1.0, 0.5), (0.6, 0.5), (1.0, 0.7) })
        {
            var spans = BurnedIn.Wordless(speech, words, minLen);
            var add = new List<Word>();
            foreach (var (a, b) in spans)
            {
                int s0 = Math.Max(0, (int)((a - 0.3) * 16000)), s1 = Math.Min(pcm.Length, (int)((b + 0.3) * 16000));
                add.AddRange(tr.TranscribeWords(pcm[s0..s1], null, CancellationToken.None)
                    .Select(w => w with { Start = w.Start + s0 / 16000.0, End = w.End + s0 / 16000.0 })
                    .Where(w => w.Prob >= minProb && (w.Start + w.End) / 2 > a && (w.Start + w.End) / 2 < b));
            }
            var all = words.Concat(add).OrderBy(w => w.Start).ToList();
            var (h, t) = Score(all);
            output.WriteLine($"min {minLen} s, prob {minProb}: {spans.Count} stretches ({spans.Sum(s => s.B - s.A):F0} s), {add.Count} words added, {h - h0} official words gained");
        }
    }
}
