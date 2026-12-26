using Asubz.Plugin.Local;
using Xunit;
using Xunit.Abstractions;
/// <summary>Run 183: random cue lists with the marks the reader sets (italics, top, ♪, dashes, "...") through
/// CueTranslator: no crash, no line ending before it starts, start order, no tag inside a line, two lines at most.</summary>
public class TranslatorFuzzTests(ITestOutputHelper o)
{
    [Fact]
    public void Random_marked_cues_come_out_well_formed()
    {
        var rnd = new Random(7);
        string[] bits = { "Where are you going?", "I was going to...", "...the store.", "- Who?", "- Me.", "♪ La la ♪", "# Happy #", "Um...", "Hmm.", "", " ", "No.", "maybe not.", "OK", "- ♪ Sing", "- Hey!", "Yes!", "A very long sentence that goes on and on well past the limit of a line." };
        var problems = new Dictionary<string, int>(); var example = new Dictionary<string, string>();
        void P(string k, string ex) { problems[k] = problems.GetValueOrDefault(k) + 1; example.TryAdd(k, ex); }
        for (var n = 0; n < 2000; n++)
        {
            var cues = new List<Cue>(); var t = 0.0;
            for (var i = rnd.Next(0, 8); i > 0; i--)
            {
                var text = string.Join(rnd.Next(3) == 0 ? "\n" : " ", Enumerable.Range(0, rnd.Next(1, 3)).Select(_ => bits[rnd.Next(bits.Length)]));
                if (rnd.Next(5) == 0) text = "<i>" + text + "</i>";
                if (rnd.Next(6) == 0) text = "{\\an8}" + text;
                t += rnd.NextDouble() * 2 - 0.3;
                var len = rnd.NextDouble() * 4;
                cues.Add(new Cue(Math.Max(0, t), Math.Max(0, t) + len, text)); t += len;
            }
            cues = cues.OrderBy(c => c.Start).ToList();   // as the reader hands them over
            var input = string.Join(" | ", cues.Select(c => $"{c.Start:F1}-{c.End:F1} {c.Text.Replace("\n", "/")}"));
            List<Cue> outp;
            try { outp = CueTranslator.Translate(cues, x => x.Select(y => y.ToUpperInvariant()).ToArray()); }
            catch (Exception e) { P("crash " + e.GetType().Name, input + " :: " + e.Message); continue; }
            for (var i = 0; i < outp.Count; i++)
            {
                var c = outp[i];
                if (c.End < c.Start) P("ends before start", input);
                if (i > 0 && c.Start < outp[i - 1].Start) P("out of order", input);
                var inner = Placement.Strip(c.Text);
                inner = Italics.IsWhole(inner) ? inner.Trim()[3..^4] : inner;
                if (inner.Contains("{\\") || inner.Contains("<i>") || inner.Contains("</i>")) P("tag inside text", input + " => " + c.Text.Replace("\n", "/"));
                if (c.Text.Split('\n').Length > 2) P("more than 2 lines", input + " => " + c.Text.Replace("\n", "/"));
            }
        }
        foreach (var (k, v) in problems) o.WriteLine($"{k}: {v}   e.g. {example[k]}");
        Assert.Empty(problems);
    }
}

public class SplitBesideOverlapTests
{
    [Fact]
    public void A_long_line_split_beside_an_overlapping_one_stays_in_start_order()
    {
        var cues = new List<Cue> { new(12.8, 15.8, "A very long sentence that goes on and on well past the limit of a line, and then some more words."),
            new(12.8, 12.9, "Sign.") };
        var o = CueTranslator.Translate(cues, x => x.ToArray());
        Assert.True(o.Count > 2);
        Assert.Equal(o.OrderBy(c => c.Start).Select(c => c.Start), o.Select(c => c.Start));
    }
}
