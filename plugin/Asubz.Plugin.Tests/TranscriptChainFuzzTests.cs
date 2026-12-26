using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;
using Xunit.Abstractions;
/// <summary>Run 184: random word streams (zero-length, overlapping, out of order, repeated starts) through the
/// transcript chain: CueBuilder, Lyrics.Mark, ShotChanges.Snap, BurnedIn.WithBurned, CueTranslator with the guards. At
/// every stage: no crash, start before end, start order, no negative time, no empty line, two lines at most.</summary>
public class TranscriptChainFuzzTests(ITestOutputHelper o)
{
    [Fact]
    public void Random_words_make_well_formed_subtitles_at_every_stage()
    {
        var rnd = new Random(11);
        string[] vocab = { "I", "don't", "know", "what", "you", "mean.", "Where?", "Here!", "Yes,", "no.", "well...", "the", "store", "and", "then", "we", "go", "home.", "Um", "Hmm.", "supercalifragilisticexpialidocious", "Mr.", "Smith", "said", "okay", "again", "never" };
        var problems = new Dictionary<string, int>(); var ex = new Dictionary<string, string>();
        void P(string k, string e) { problems[k] = problems.GetValueOrDefault(k) + 1; ex.TryAdd(k, e); }
        void Check(string stage, List<Cue> cs, string input)
        {
            for (var i = 0; i < cs.Count; i++)
            {
                var c = cs[i];
                if (c.End <= c.Start) P(stage + ": ends at or before start", $"{c.Start:F3}-{c.End:F3} '{c.Text}'  << {input}");
                if (i > 0 && c.Start < cs[i - 1].Start) P(stage + ": out of order", input);
                if (c.Start < 0) P(stage + ": negative time", input);
                if (c.Text.Split('\n').Length > 2) P(stage + ": more than 2 lines", c.Text.Replace("\n", "/"));
                if (string.IsNullOrWhiteSpace(c.Text)) P(stage + ": empty text", input);
            }
        }
        for (var n = 0; n < 1500; n++)
        {
            var words = new List<Word>(); var t = rnd.NextDouble() * 2;
            for (var i = rnd.Next(0, 60); i > 0; i--)
            {
                var len = rnd.Next(4) == 0 ? rnd.NextDouble() * 3 : 0.05 + rnd.NextDouble() * 0.5;
                if (rnd.Next(5) == 0) len = 0;                                   // zero-length word
                words.Add(new Word(t, t + len, vocab[rnd.Next(vocab.Length)], 1, rnd.NextDouble()));
                t += len + (rnd.Next(6) == 0 ? rnd.NextDouble() * 4 : rnd.NextDouble() * 0.2);
                if (rnd.Next(5) == 0) t -= rnd.NextDouble() * 0.3;              // the next word overlaps this one
                if (rnd.Next(8) == 0) t = words[^1].Start;                       // same start as the last
                t = Math.Max(0, t);
            }
            if (rnd.Next(4) == 0) words = words.OrderBy(_ => rnd.Next()).ToList();   // out of order
            var input = string.Join(" ", words.Take(12).Select(w => $"{w.Start:F2}:{w.Text}"));
            try
            {
                var cues = CueBuilder.Build(words); Check("build", cues, input);
                if (cues.Count > 0)
                {
                    var sung = cues.Where(_ => rnd.Next(4) == 0).Select(c => (c.Start, c.End)).ToList();
                    Lyrics.Mark(cues, sung); Check("lyrics", cues, input);
                    var cuts = Enumerable.Range(0, rnd.Next(0, 30)).Select(_ => rnd.NextDouble() * (t + 2)).OrderBy(x => x).ToList();
                    cues = ShotChanges.Snap(cues, cuts); Check("snap", cues, input);
                    var burned = Enumerable.Range(0, rnd.Next(0, 4)).Select(_ => { var a = rnd.NextDouble() * t; return new Cue(a, a + 0.5 + rnd.NextDouble() * 3, "SIGN TEXT"); }).ToList();
                    cues = BurnedIn.WithBurned(cues, burned); Check("burned", cues, input);
                }
                var tr = CueTranslator.Translate(cues, x => OpusMtTranslator.Guarded(x, y => y.Select(z => z.ToUpperInvariant()).ToArray()));
                Check("translate", tr, input);
            }
            catch (Exception e) { P("crash " + e.GetType().Name, input + " :: " + e.Message); }
        }
        foreach (var (k, v) in problems) o.WriteLine($"{k}: {v}   e.g. {ex[k]}");
        Assert.Empty(problems);
    }
}
