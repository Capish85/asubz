using System.Text.Json;
using Asubz.Plugin.Local;
using Xunit;

namespace Asubz.Plugin.Tests;

/// <summary>Run 118: speaker dashes.</summary>
public class SpeakerTurnsTests
{
    private static Word W(double s, string t) => new(s, s + 0.4, t);

    [Fact]
    public void One_inner_sentence_end_is_a_boundary()
    {
        Assert.Equal(2, SpeakerTurns.Boundary(new[] { W(0, "Where"), W(0.5, "he?"), W(1, "Gone"), W(1.5, "now") }));
        Assert.Equal(-1, SpeakerTurns.Boundary(new[] { W(0, "No."), W(0.5, "No."), W(1, "No.") }));   // three sentences
        Assert.Equal(-1, SpeakerTurns.Boundary(new[] { W(0, "Hello"), W(0.5, "there.") }));            // one
        Assert.Equal(1, SpeakerTurns.Boundary(new[] { W(0, "\"Go!\""), W(0.5, "Fine") }));
    }

    [Fact]
    public void A_change_gives_the_cue_two_dashed_turns()
    {
        var words = new List<Word> { W(1, "Where"), W(1.5, "is"), W(2, "he?"), W(3, "He's"), W(3.5, "gone."), W(6, "Okay."), W(6.5, "Fine.") };
        var cues = new List<Cue> { new(1, 4, "Where is he? He's gone."), new(6, 7, "Okay. Fine.") };
        Assert.Equal(1, SpeakerTurns.Mark(cues, words, new[] { 3.0, 6.5 + 1 }));
        Assert.Equal("- Where is he?\n- He's gone.", cues[0].Text);
        Assert.Equal("Okay. Fine.", cues[1].Text);
        Assert.Equal(0, SpeakerTurns.Mark(cues, words, new[] { 3.0 }));   // already dashed
    }

    [Fact]
    public void Edited_text_is_left_alone()
    {
        var words = new List<Word> { W(1, "Where"), W(2, "he?"), W(3, "Gone.") };
        var cues = new List<Cue> { new(1, 4, "Something else entirely. Gone.") };
        Assert.Equal(0, SpeakerTurns.Mark(cues, words, new[] { 3.0 }));
    }

    [Fact]
    public void Too_short_audio_has_no_features() => Assert.Null(SpeakerTurns.Fbank(new short[399], 0, 399));

    [EnvFact("ASUBZ_SPEAKER_MODEL")]
    public void Embeddings_match_the_python_reference()
    {
        var bench = Path.GetFullPath("../../../../../.bench/acc_fc");
        var pcm = Wav.ReadDialogue16k(Path.Combine(bench, "TED.wav"), out _);
        var refs = JsonSerializer.Deserialize<Dictionary<string, float[]>>(File.ReadAllText(Path.Combine(bench, "TED.spkref.json")))!;
        using var m = new SpeakerTurns(Environment.GetEnvironmentVariable("ASUBZ_SPEAKER_MODEL")!, 4);
        foreach (var (k, v) in refs)
        {
            var p = k.Split('-').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var e = m.Embed(pcm, (int)(p[0] * 16000), (int)(p[1] * 16000))!;
            Assert.True(SpeakerTurns.Cosine(e, v) > 0.999, $"{k}: {SpeakerTurns.Cosine(e, v)}");
        }
    }
}

/// <summary>Hand-run: dashes on Asubz's own cues of the bench clips, against the official cues' dashes.</summary>
public class SpeakerDashBench(Xunit.Abstractions.ITestOutputHelper log)
{
    [EnvFact("ASUBZ_SPEAKER_MODEL")]
    public void Dashes_on_our_cues()
    {
        var bench = Path.GetFullPath("../../../../../.bench/acc_fc");
        using var m = new SpeakerTurns(Environment.GetEnvironmentVariable("ASUBZ_SPEAKER_MODEL")!, 6);
        int cand = 0, marked = 0, right = 0, wrongs = 0, official = 0, sec = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var wav in Directory.GetFiles(bench, "*.wav"))
        {
            var clip = Path.ChangeExtension(wav, null);
            if (!File.Exists(clip + ".h1.json")) continue;
            var raw = JsonDocument.Parse(File.ReadAllText(clip + ".h1.json")).RootElement.EnumerateArray()
                .Select(x => new Word(x[0].GetDouble(), x[1].GetDouble(), x[2].GetString()!, 1, x[3].GetDouble())).ToList();
            var refs = JsonDocument.Parse(File.ReadAllText(clip + ".ref.json")).RootElement.EnumerateArray()
                .Select(x => (S: x[0].GetDouble(), E: x[1].GetDouble(), T: x[2].GetString()!)).ToList();
            var pcm = Wav.ReadDialogue16k(wav, out _);
            sec += pcm.Length / 16000;
            var cues = CueBuilder.Build(raw);
            cand += cues.Count(c => SpeakerTurns.Boundary(raw.Where(w => w.Start >= c.Start - 0.01 && w.Start < c.End).ToList()) >= 0);
            var ch = m.Changes(cues, raw, pcm, CancellationToken.None);
            var before = cues.Select(c => c.Text).ToList();
            marked += SpeakerTurns.Mark(cues, raw, ch);
            official += refs.Count(r => r.T.TrimStart().StartsWith('-'));
            for (var i = 0; i < cues.Count; i++)
            {
                if (cues[i].Text == before[i]) continue;
                var cw = raw.Where(w => w.Start >= cues[i].Start - 0.01 && w.Start < cues[i].End).ToList();
                var k = SpeakerTurns.Boundary(cw);
                double a = (cw[k - 1].Start + cw[k - 1].End) / 2, b = (cw[k].Start + cw[k].End) / 2;
                var span = refs.Where(r => r.S <= a + 0.2 && r.E >= b - 0.2).ToList();
                var verdict = span.Count == 0 ? "unknown" : span.Any(r => r.T.TrimStart().StartsWith('-')) ? "RIGHT" : "wrong";
                if (verdict == "RIGHT") right++; else if (verdict == "wrong") wrongs++;
                log.WriteLine($"{verdict} {Path.GetFileName(clip)} {cues[i].Start:F1}: {cues[i].Text.Replace('\n', ' ')}");
            }
        }
        log.WriteLine($"{sec} s audio in {sw.Elapsed.TotalSeconds:F1} s; cues with two sentences {cand}; dashed {marked}: {right} right, {wrongs} wrong (one official cue without dashes spans the boundary), the rest unknown; official dash cues {official}");
    }
}

/// <summary>Hand-run (network): the new models download from their pinned addresses and pass their hash checks.</summary>
public class NewModelDownloadTests
{
    [EnvFact("ASUBZ_DOWNLOAD_TEST")]
    public async Task Voice_and_translation_models_download()
    {
        var root = Directory.CreateTempSubdirectory("asubz-dl").FullName;
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        var store = new ModelStore(root, http, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        foreach (var set in new[] { ModelStore.Speaker, ModelStore.Songs, ModelStore.OpusEnDe, ModelStore.OpusEnNo })
        {
            var dir = await store.EnsureAsync(set, null, CancellationToken.None);
            Assert.True(store.IsReady(set));
            Assert.All(set.Files, f => Assert.Equal(f.Size, new FileInfo(Path.Combine(dir, f.Name)).Length));
        }
        using var t = new SpeakerTurns(Path.Combine(store.DirOf(ModelStore.Speaker), ModelStore.Speaker.Files[0].Name), 2);
        Assert.NotNull(t.Embed(new short[16000], 0, 16000));
        using var songs = new SongCheck(Path.Combine(store.DirOf(ModelStore.Songs), ModelStore.Songs.Files[0].Name), 2);
        Assert.True(songs.Singing(new short[16000 * 10], 2) < SongCheck.Threshold);   // silence
        Directory.Delete(root, true);
    }
}
