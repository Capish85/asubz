using System.Diagnostics;
using System.Text.Json;
using Asubz.Plugin.Local;
using Xunit;
using Xunit.Abstractions;

/// <summary>The C# Opus-MT port against the Python reference (engine/bench/opus_onnx.py).
/// Set ASUBZ_MT_REF (reference translations JSON) and ASUBZ_SPM_REF (reference SentencePiece pieces) to run.</summary>
public class TranslationParityTests(ITestOutputHelper log)
{
    private const int OpusMtBatch = 8;

    private sealed record Ref(string[] en, string[] sv, string[] es, string sv_dir, string es_dir);
    private sealed record Pieces(string t, string[] p);

    [EnvFact("ASUBZ_SPM_REF", "ASUBZ_MT_REF")]
    public void Tokenizer_matches_sentencepiece()
    {
        var spm = Environment.GetEnvironmentVariable("ASUBZ_SPM_REF");
        var mt = Environment.GetEnvironmentVariable("ASUBZ_MT_REF");
        if (spm is null || mt is null) return;
        var r = JsonSerializer.Deserialize<Ref>(File.ReadAllText(mt))!;
        var cases = JsonSerializer.Deserialize<Pieces[]>(File.ReadAllText(spm))!;
        using var m = new OpusMt(r.sv_dir, 2);
        var bad = cases.Where(c => !m.Pieces(c.t).SequenceEqual(c.p)).ToList();
        foreach (var b in bad.Take(5)) log.WriteLine($"{b.t}\n  py: {string.Join(' ', b.p)}\n  cs: {string.Join(' ', m.Pieces(b.t))}");
        log.WriteLine($"{cases.Length - bad.Count}/{cases.Length} identical");
        Assert.True(bad.Count <= cases.Length / 100, $"{bad.Count} of {cases.Length} tokenizations differ");
    }

    [EnvFact("ASUBZ_MT_REF")]
    public void Translations_match_python()
    {
        var mt = Environment.GetEnvironmentVariable("ASUBZ_MT_REF");
        if (mt is null) return;
        var r = JsonSerializer.Deserialize<Ref>(File.ReadAllText(mt))!;
        foreach (var (lang, dir, refs) in new[] { ("sv", r.sv_dir, r.sv), ("es", r.es_dir, r.es) })
        {
            using var m = new OpusMt(dir, 8);
            var sw = Stopwatch.StartNew();
            var single = r.en.Select(x => m.Translate(x)).ToArray();
            var t1 = sw.Elapsed.TotalSeconds; sw.Restart();
            var hyp = r.en.Chunk(OpusMtBatch).SelectMany(c => m.Translate(c)).ToArray();
            var t2 = sw.Elapsed.TotalSeconds;
            Assert.Equal(single.Zip(refs).Count(p => p.First == p.Second), refs.Length);   // one at a time: exact
            var same = hyp.Zip(refs).Count(p => p.First == p.Second);
            log.WriteLine($"{lang}: batched {same}/{hyp.Length} identical; {t1 / hyp.Length:F3} s per sentence alone, {t2 / hyp.Length:F3} batched");
            foreach (var (h, x) in hyp.Zip(refs).Where(p => p.First != p.Second).Take(3)) log.WriteLine($"  py: {x}\n  cs: {h}");
            // batching changes int8 activation scales, so wording can differ; quality is scored on FLORES in Python
            Assert.True(same >= hyp.Length / 2, $"{lang}: only {same} of {hyp.Length} identical");
        }
    }

    /// <summary>Writes batched translations of FLORES (ASUBZ_FLORES_EN) to ASUBZ_MT_OUT/{lang}.txt for scoring.</summary>
    [EnvFact("ASUBZ_MT_REF", "ASUBZ_FLORES_EN", "ASUBZ_MT_OUT")]
    public void Batched_flores_output()
    {
        var mt = Environment.GetEnvironmentVariable("ASUBZ_MT_REF");
        var en = Environment.GetEnvironmentVariable("ASUBZ_FLORES_EN");
        var outDir = Environment.GetEnvironmentVariable("ASUBZ_MT_OUT");
        if (mt is null || en is null || outDir is null) return;
        var r = JsonSerializer.Deserialize<Ref>(File.ReadAllText(mt))!;
        var src = File.ReadAllLines(en).Take(200).ToArray();
        foreach (var (lang, dir) in new[] { ("sv", r.sv_dir), ("es", r.es_dir) })
        {
            using var m = new OpusMt(dir, 8);
            var sw = Stopwatch.StartNew();
            var hyp = OpusMtTranslator.TranslateAll(m, src, OpusMtBatch, CancellationToken.None);
            log.WriteLine($"{lang}: {sw.Elapsed.TotalSeconds / src.Length:F3} s per sentence");
            File.WriteAllLines(Path.Combine(outDir, lang + ".txt"), hyp);
        }
    }

    /// <summary>Speed on a real transcript: translates the cues of ASUBZ_MT_SRT (an English .srt) to both languages.</summary>
    [EnvFact("ASUBZ_MT_REF", "ASUBZ_MT_SRT")]
    public void Translation_speed_on_a_transcript()
    {
        var mt = Environment.GetEnvironmentVariable("ASUBZ_MT_REF");
        var srt = Environment.GetEnvironmentVariable("ASUBZ_MT_SRT");
        if (mt is null || srt is null) return;
        var r = JsonSerializer.Deserialize<Ref>(File.ReadAllText(mt))!;
        var cues = File.ReadAllText(srt).Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(b =>
        {
            var l = b.Split('\n');
            var t = l[1].Split(" --> ");
            static double S(string x) => TimeSpan.ParseExact(x, @"hh\:mm\:ss\,fff", null).TotalSeconds;
            return new Cue(S(t[0]), S(t[1]), string.Join('\n', l.Skip(2)));
        }).ToList();
        foreach (var (lang, dir) in new[] { ("sv", r.sv_dir), ("es", r.es_dir) })
        {
            var sw = Stopwatch.StartNew();
            using var m = new OpusMt(dir, 8);
            var res = CueTranslator.Translate(cues, t => OpusMtTranslator.TranslateAll(m, t, 8, CancellationToken.None));
            log.WriteLine($"{lang}: {cues.Count} cues ({cues[^1].End:F0} s of film) in {sw.Elapsed.TotalSeconds:F1} s, {res.Count} cues out");
            var lines = res.SelectMany(c => c.Text.Split('\n')).ToList();
            log.WriteLine($"  lines over {CueBuilder.MaxCharsLine} chars: {lines.Count(l => l.Length > CueBuilder.MaxCharsLine)} of {lines.Count}; longest {lines.Max(l => l.Length)}");
        }
    }
}
