using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 49: a sentence Opus-MT condensed to its first clause is translated again clause by clause.</summary>
public class DroppedClauseTests
{
    private static readonly Dictionary<string, string> Model = new()
    {
        ["We ain't got no more bourbon though, I can tell you that."] = "Vi har inte mer bourbon.",
        ["We ain't got no more bourbon though"] = "Vi har dock ingen mer bourbon",
        ["I can tell you that."] = "Det kan jag säga dig.",
        ["Okay, see you tomorrow at the office then."] = "Okej, vi ses i morgon på kontoret då.",
    };

    private static string[] Translate(IReadOnlyList<string> segs) => segs.Select(s => Model.TryGetValue(s, out var t) ? t : "?").ToArray();

    [Fact]
    public void A_dropped_clause_comes_back_and_complete_translations_are_left_alone()
    {
        var calls = 0;
        var res = OpusMtTranslator.Guarded(
            new[] { "We ain't got no more bourbon though, I can tell you that.", "Okay, see you tomorrow at the office then." },
            segs => { calls++; return Translate(segs); });

        Assert.Equal("Vi har dock ingen mer bourbon, det kan jag säga dig.", res[0]);
        Assert.Equal("Okej, vi ses i morgon på kontoret då.", res[1]);
        Assert.Equal(2, calls);   // one retry batch, only for the condensed one
    }

    [Fact]
    public void No_retry_when_nothing_was_condensed()
    {
        var calls = 0;
        OpusMtTranslator.Guarded(new[] { "Okay, see you tomorrow at the office then." }, segs => { calls++; return Translate(segs); });
        Assert.Equal(1, calls);
    }
}
