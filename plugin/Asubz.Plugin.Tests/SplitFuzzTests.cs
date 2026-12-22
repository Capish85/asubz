using System.Diagnostics;
using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 51: the character-balanced split never loses, reorders or empties words, and stays fast.</summary>
public class SplitFuzzTests
{
    [Fact]
    public void Random_units_keep_every_word_in_order()
    {
        var rnd = new Random(51);
        for (var run = 0; run < 3000; run++)
        {
            var n = rnd.Next(1, 120);
            var words = Enumerable.Range(0, n).Select(_ => new string('x', rnd.Next(1, 16)) + (rnd.Next(6) == 0 ? "," : "")).ToArray();
            var weights = Enumerable.Range(0, rnd.Next(1, 9)).Select(_ => rnd.Next(1, 90)).ToList();
            var parts = CueTranslator.Split(string.Join(' ', words), weights);
            Assert.Equal(weights.Count, parts.Count);
            Assert.Equal(string.Join(' ', words), string.Join(' ', parts.Where(p => p.Length > 0)));
            if (n >= weights.Count) Assert.All(parts, p => Assert.NotEmpty(p));
        }
    }

    [Fact]
    public void The_largest_searched_unit_is_fast()
    {
        var text = string.Join(' ', Enumerable.Range(0, 400).Select(i => i % 7 == 0 ? "ordet," : "långaord"));
        var sw = Stopwatch.StartNew();
        var parts = CueTranslator.Split(text, Enumerable.Repeat(30, 40).ToList());
        Assert.Equal(40, parts.Count);
        Assert.True(sw.Elapsed.TotalSeconds < 2, $"{sw.Elapsed.TotalSeconds:F2} s");
    }
}
