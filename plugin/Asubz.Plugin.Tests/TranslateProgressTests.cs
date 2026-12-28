using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 227: the clause retry reported progress from 0 again.</summary>
public class TranslateProgressTests
{
    private sealed class Seen : IProgress<double> { public readonly List<double> All = new(); public void Report(double v) => All.Add(v); }

    [Fact]
    public void Progress_never_goes_back_when_long_sentences_are_retried_by_clause()
    {
        var seen = new Seen();
        // the first pass drops most of the long sentence; the retry gets its clauses
        var run = OpusMtTranslator.FirstReports((segs, p) =>
        {
            for (var i = 0; i < segs.Count; i++) p?.Report((i + 1) / (double)segs.Count);
            return segs.Select(x => x.Contains(',') && x.Split(' ').Length >= 8 ? "Kort." : x).ToArray();
        }, seen);
        var outp = OpusMtTranslator.Guarded(new[] { "We ain't got no more bourbon though, I can tell you that, my friend.", "Hi." }, run);
        Assert.NotEqual("Kort.", outp[0]);   // the retry ran
        Assert.Equal(seen.All.OrderBy(x => x), seen.All);
        Assert.Equal(1.0, seen.All[^1]);
    }
}
