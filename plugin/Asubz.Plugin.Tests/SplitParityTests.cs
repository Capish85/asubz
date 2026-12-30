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

    private static string Show(List<List<int>> units) => string.Join(",", units.Select(g => "[" + string.Join(" ", g) + "]"));
}
