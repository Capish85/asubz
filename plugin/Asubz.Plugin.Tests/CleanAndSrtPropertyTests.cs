using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;
using Xunit.Abstractions;
/// <summary>Run 185: EnglishText.Clean on random text gives what a second cleaning keeps; Srt.Write then Srt.Read gives
/// the same lines back.</summary>
public class CleanAndSrtPropertyTests(ITestOutputHelper o)
{
    [Fact]
    public void Cleaning_twice_changes_nothing_and_srt_round_trips()
    {
        var rnd = new Random(5);
        string[] bits = { "Hello", "there", "-", "- ", "-Who", ">>", "JOHN:", "12:30", "<i>", "</i>", "<b>", "{\\an8}", "{\\i1}", "\\N", "\\h", "♪", "♫", "#", "...", "…", "[MUSIC]", "(laughs)", "m 0 0 l 10 10", "I", "i'm", "WHAT?", "é", "\n", " ", "  ", "'", "\"", "¿Qué?", "1984", "-10" };
        var p = new Dictionary<string, int>(); var ex = new Dictionary<string, string>();
        void P(string k, string e) { p[k] = p.GetValueOrDefault(k) + 1; ex.TryAdd(k, e); }
        for (var n = 0; n < 5000; n++)
        {
            var s = string.Concat(Enumerable.Range(0, rnd.Next(1, 9)).Select(_ => bits[rnd.Next(bits.Length)] + (rnd.Next(2) == 0 ? " " : "")));
            string a;
            try { a = EnglishText.Clean(s); } catch (Exception e) { P("clean crash", s + " :: " + e.Message); continue; }
            var b = EnglishText.Clean(a);
            if (a != b) P("clean not idempotent", $"[{s.Replace("\n", "/")}] -> [{a.Replace("\n", "/")}] -> [{b.Replace("\n", "/")}]");
        }
        for (var n = 0; n < 2000; n++)
        {
            var cues = new List<Cue>(); var t = 0.0;
            for (var i = rnd.Next(1, 6); i > 0; i--)
            {
                var text = string.Join(rnd.Next(2) == 0 ? "\n" : " ", Enumerable.Range(0, rnd.Next(1, 4)).Select(_ => bits[rnd.Next(bits.Length)])).Trim();
                if (text.Length == 0) continue;
                t += rnd.NextDouble(); var len = 0.001 + rnd.NextDouble() * 3;
                cues.Add(new Cue(Math.Round(t, 3), Math.Round(t + len, 3), text)); t += len;
            }
            var back = Srt.Read(Srt.Write(cues));
            var want = cues.Select(c => (c.Start, c.End, T: string.Join('\n', c.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)))).Where(x => x.T.Length > 0).ToList();
            var got = back.Select(c => (c.Start, c.End, T: c.Text)).ToList();
            if (want.Count != got.Count || want.Zip(got).Any(z => Math.Abs(z.First.Start - z.Second.Start) > 0.0005 || Math.Abs(z.First.End - z.Second.End) > 0.0005 || z.First.T != z.Second.T)) P("srt round trip", string.Join(" | ", want.Select(x => $"{x.Start}-{x.End} {x.T.Replace("\n", "/")}")) + "  GOT  " + string.Join(" | ", got.Select(x => $"{x.Start}-{x.End} {x.T.Replace("\n", "/")}")));
        }
        foreach (var (k, v) in p) o.WriteLine($"{k}: {v}   e.g. {ex[k]}");
        Assert.Empty(p);
    }
}

public class LineStartStepsTests
{
    [Theory]
    [InlineData("JOHN: -Who is it?", "- Who is it?")]
    [InlineData("JOHN: >> Who is it?", "- Who is it?")]
    [InlineData(">> JOHN: Who is it?", "- Who is it?")]
    [InlineData("-JOHN: Who is it?", "- Who is it?")]
    public void Speaker_marks_in_any_order_clean_in_one_go(string raw, string want)
    {
        Assert.Equal(want, EnglishText.Clean(raw));
        Assert.Equal(want, EnglishText.Clean(EnglishText.Clean(raw)));
    }
}
