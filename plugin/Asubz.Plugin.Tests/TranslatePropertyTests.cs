using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 247: the whole translation step on random subtitles, with translators that answer shorter, longer, or
/// with nothing: the result is always valid subtitles.</summary>
public class TranslatePropertyTests
{
    private static readonly string[] Words = { "where", "are", "you", "going", "tonight", "I", "don't", "know", "the", "station", "is", "closed" };

    [Fact]
    public void Translations_are_always_valid_subtitles()
    {
        var rnd = new Random(247);
        Func<IReadOnlyList<string>, string[]>[] engines =
        {
            t => t.Select(x => x).ToArray(),
            t => t.Select(x => x + " " + x).ToArray(),                                 // twice as long
            t => t.Select(x => x.Split(' ')[0]).ToArray(),                           // one word
            t => t.Select(_ => "").ToArray(),                                          // nothing
            t => t.Select(x => string.Join(' ', Enumerable.Repeat("långtordigt", 30))).ToArray(),   // far too long
        };
        for (var run = 0; run < 2000; run++)
        {
            var t = 0.0;
            var cues = new List<Cue>();
            for (var i = rnd.Next(1, 30); i > 0; i--)
            {
                t += rnd.NextDouble() * 3;
                var n = rnd.Next(1, 12);
                var text = string.Join(' ', Enumerable.Range(0, n).Select(_ => Words[rnd.Next(Words.Length)])) + (rnd.Next(3) == 0 ? "" : rnd.Next(2) == 0 ? "." : "?");
                text = rnd.Next(12) switch
                {
                    0 => "<i>" + text + "</i>", 1 => Placement.Top + text, 2 => "- " + text + " - Yes.", 3 => Lyrics.Wrap(text), _ => text,
                };
                var len = 0.3 + rnd.NextDouble() * 6;
                cues.Add(new Cue(Math.Round(t, 3), Math.Round(t + len, 3), CueBuilder.Wrap(text)));
                t += len * rnd.NextDouble();   // sometimes overlapping, as some English subtitles do
            }
            var engine = engines[run % engines.Length];
            var outp = CueTranslator.Translate(cues, engine);
            foreach (var c in outp)
            {
                Assert.True(c.End > c.Start, $"{c.Start}-{c.End} {c.Text}");
                Assert.True(c.Text.Count(ch => ch == '\n') <= 1 || c.Text.StartsWith(Placement.Top), c.Text);
                Assert.True(!c.Text.Contains("<i>") || (c.Text.Contains("</i>") && c.Text.IndexOf("<i>") < c.Text.IndexOf("</i>")), c.Text);
                Assert.False(c.Text.Contains(Placement.Top) && !c.Text.StartsWith(Placement.Top), c.Text);
            }
            Assert.True(outp.Zip(outp.Skip(1)).All(p => p.First.Start <= p.Second.Start + 1e-9), "out of order");
            Assert.True(outp.Min(c => (double?)c.Start) is null or >= 0);
            _ = Srt.Read(Srt.Write(outp));
        }
    }
}
