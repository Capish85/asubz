using System.Text.Json;
using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 282: the plugin's cue grouping and splitting against the GPU engine's (engine/asubz_engine/translate.py),
/// which must do alike: the engine writes its answers to 600 random cases in engine/tests/fixtures/split_parity.json,
/// and an engine test checks that file still matches the engine.</summary>
public class SplitParityTests
{
    private static JsonElement Fixture()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "engine", "tests", "fixtures", "split_parity.json"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "engine", "tests", "fixtures", "split_parity.json"))).RootElement;
    }

    [Fact]
    public void Cues_are_grouped_as_the_engine_groups_them()
    {
        var n = 0;
        foreach (var u in Fixture().GetProperty("units").EnumerateArray())
        {
            var cues = u.GetProperty("cues").EnumerateArray()
                .Select(c => new Cue(c.GetProperty("start").GetDouble(), c.GetProperty("end").GetDouble(), c.GetProperty("text").GetString()!)).ToList();
            var want = u.GetProperty("units").EnumerateArray().Select(g => g.EnumerateArray().Select(i => i.GetInt32()).ToList()).ToList();
            var got = CueTranslator.Units(cues);
            Assert.True(want.Count == got.Count && want.Zip(got).All(p => p.First.SequenceEqual(p.Second)),
                $"{string.Join(" | ", cues.Select(c => c.Text))}: engine {Show(want)}, plugin {Show(got)}");
            n++;
        }
        Assert.Equal(300, n);
    }

    [Fact]
    public void Translations_are_split_over_the_cues_as_the_engine_splits_them()
    {
        var n = 0;
        foreach (var s in Fixture().GetProperty("splits").EnumerateArray())
        {
            var text = s.GetProperty("text").GetString()!;
            var weights = s.GetProperty("weights").EnumerateArray().Select(w => w.GetInt32()).ToList();
            var want = s.GetProperty("parts").EnumerateArray().Select(p => p.GetString()!).ToList();
            Assert.Equal(want, CueTranslator.Split(text, weights));
            n++;
        }
        Assert.Equal(300, n);
    }

    /// <summary>Run 283: the guards around the model (sound-only lines, dialogue turns, sentences, cleaning and taming
    /// the output, and all of them together with a fake model that reverses each text's words).</summary>
    [Fact]
    public void The_translation_guards_answer_as_the_engines_do()
    {
        var g = Fixture().GetProperty("guards");
        static List<string> Strings(JsonElement e) => e.EnumerateArray().Select(x => x.GetString()!).ToList();
        var texts = Strings(g.GetProperty("texts"));
        var pairs = g.GetProperty("pairs").EnumerateArray().Select(p => (Out: p.GetProperty("output").GetString()!, Src: p.GetProperty("source").GetString()!)).ToList();
        var bad = new List<string>();
        void Check<T>(string what, string input, T want, T got, Func<T, T, bool> same)
        {
            if (!same(want, got)) bad.Add($"{what}({input}): engine {Fmt(want)}, plugin {Fmt(got)}");
        }
        static string Fmt(object? o) => o is IEnumerable<string> l ? "[" + string.Join(" | ", l) + "]" : $"{o}";

        var ns = g.GetProperty("non_speech").EnumerateArray().Select(x => x.GetBoolean()).ToList();
        var turns = g.GetProperty("turns").EnumerateArray().Select(Strings).ToList();
        var sents = g.GetProperty("sentences").EnumerateArray().Select(Strings).ToList();
        for (var i = 0; i < texts.Count; i++)
        {
            Check("non_speech", texts[i], ns[i], OpusMtTranslator.IsNonSpeech(texts[i]), (a, b) => a == b);
            Check("turns", texts[i], turns[i], OpusMtTranslator.Turns(texts[i]), (a, b) => a.SequenceEqual(b));
            Check("sentences", texts[i], sents[i], OpusMtTranslator.Sentences(texts[i]), (a, b) => a.SequenceEqual(b));
        }
        var clean = Strings(g.GetProperty("clean"));
        var tame = Strings(g.GetProperty("tame"));
        for (var i = 0; i < pairs.Count; i++)
        {
            Check("clean", $"{pairs[i].Out} / {pairs[i].Src}", clean[i], OpusMtTranslator.Clean(pairs[i].Out, pairs[i].Src), (a, b) => a == b);
            Check("tame", $"{pairs[i].Out} / {pairs[i].Src}", tame[i], OpusMtTranslator.Tame(pairs[i].Out, pairs[i].Src), (a, b) => a == b);
        }
        var batches = g.GetProperty("batches").EnumerateArray().Select(Strings).ToList();
        var guarded = g.GetProperty("guarded").EnumerateArray().Select(Strings).ToList();
        static string[] Fake(IReadOnlyList<string> batch) =>
            batch.Select(t => string.Join(' ', t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Reverse())).ToArray();
        for (var i = 0; i < batches.Count; i++)
            Check("guarded", string.Join(" | ", batches[i]), guarded[i], OpusMtTranslator.Guarded(batches[i], Fake).ToList(), (a, b) => a.SequenceEqual(b));

        Assert.True(bad.Count == 0, $"{bad.Count} differences:\n" + string.Join("\n", bad.Take(15)));
    }

    /// <summary>Run 284: whole translations of cues (lines at the top, italics, song lines, speaker dashes, overlaps,
    /// long and short lines) with a fake model: the engine's translate_cues, which applies the guards itself, against
    /// the plugin's Translate with the guards applied in the model call, as TranslateAll does.</summary>
    [Fact]
    public void Whole_translations_come_out_as_the_engines_do()
    {
        static string[] Fake(IReadOnlyList<string> batch) => batch.Select(t =>
        {
            var w = t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(' ', w.Reverse()) + (w.Length % 3 == 0 ? " y un poco más largo que antes" : "");
        }).ToArray();
        static List<Cue> Cues(JsonElement e) => e.EnumerateArray()
            .Select(c => new Cue(c.GetProperty("start").GetDouble(), c.GetProperty("end").GetDouble(), c.GetProperty("text").GetString()!)).ToList();
        static string Fmt(IEnumerable<Cue> cs) => string.Join(" | ", cs.Select(c => $"{c.Start:0.###}-{c.End:0.###} {c.Text.Replace("\n", "/")}"));
        var bad = new List<string>();
        var n = 0;
        foreach (var f in Fixture().GetProperty("films").EnumerateArray())
        {
            var input = Cues(f.GetProperty("cues"));
            var want = Cues(f.GetProperty("out"));
            var got = CueTranslator.Translate(input, texts => OpusMtTranslator.Guarded(texts, Fake));
            var same = want.Count == got.Count && want.Zip(got).All(p =>
                Math.Abs(p.First.Start - p.Second.Start) < 1e-6 && Math.Abs(p.First.End - p.Second.End) < 1e-6 && p.First.Text == p.Second.Text);
            if (!same) bad.Add($"IN  {Fmt(input)}\n  engine {Fmt(want)}\n  plugin {Fmt(got)}");
            n++;
        }
        Assert.Equal(150, n);
        Assert.True(bad.Count == 0, $"{bad.Count} of {n} differ:\n" + string.Join("\n", bad.Take(6)));
    }

    private static string Show(List<List<int>> units) => string.Join(",", units.Select(g => "[" + string.Join(" ", g) + "]"));
}
