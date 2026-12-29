using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 245: the split of a translated sentence back over its lines, on random input: every word once, in order,
/// one part per line, none empty while there are words enough.</summary>
public class SplitPropertyTests
{
    [Fact]
    public void Every_word_lands_once_in_order()
    {
        var rnd = new Random(245);
        string Word() => new string(Enumerable.Range(0, rnd.Next(1, 14)).Select(_ => (char)('a' + rnd.Next(26))).ToArray()) + (rnd.Next(8) == 0 ? "," : "");
        for (var run = 0; run < 3000; run++)
        {
            var k = rnd.Next(1, 5);
            var n = rnd.Next(1, run % 10 == 0 ? 500 : 60);
            var words = Enumerable.Range(0, n).Select(_ => Word()).ToArray();
            var weights = Enumerable.Range(0, k).Select(_ => rnd.Next(0, 90)).ToList();
            var parts = CueTranslator.Split(string.Join(' ', words), weights);
            Assert.Equal(k, parts.Count);
            Assert.Equal(words, parts.SelectMany(p => p.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToArray());
            if (n >= k) Assert.All(parts, p => Assert.NotEmpty(p));
        }
    }

    [Fact]
    public void Wrapping_keeps_the_words_and_the_line_limit()
    {
        var rnd = new Random(2451);
        for (var run = 0; run < 5000; run++)
        {
            var words = Enumerable.Range(0, rnd.Next(1, 16)).Select(_ => rnd.Next(10) == 0 ? "-" : new string('x', rnd.Next(1, 12))).ToList();
            var text = string.Join(' ', words);
            var w = CueBuilder.Wrap(text);
            Assert.Equal(words, w.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            Assert.True(w.Count(c => c == '\n') <= 1, w);
            if (CueBuilder.Fits(text) && words.Count(x => x == "-") != 2) Assert.All(w.Split('\n'), l => Assert.True(l.Length <= CueBuilder.MaxCharsLine, w));
        }
    }

    [Fact]
    public void A_written_file_reads_back_the_same()
    {
        var rnd = new Random(2452);
        string[] bits = { "Hello", "<i>so</i>", "1984", "-", "♪", "{\\an8}", "a.m.", "what?", "OK", "..." };
        for (var run = 0; run < 500; run++)
        {
            var t = 0.0;
            var cues = Enumerable.Range(0, rnd.Next(1, 40)).Select(i =>
            {
                t += rnd.NextDouble() * 5;
                var lines = Enumerable.Range(0, rnd.Next(1, 3)).Select(_ => string.Join(' ', Enumerable.Range(0, rnd.Next(1, 6)).Select(_ => bits[rnd.Next(bits.Length)])));
                return new Cue(Math.Round(t, 3), Math.Round(t + 0.5 + rnd.NextDouble() * 4, 3), string.Join('\n', lines));
            }).ToList();
            var back = Srt.Read(Srt.Write(cues));
            static (long, long, string) Ms(Cue c) => ((long)Math.Round(c.Start * 1000), (long)Math.Round(c.End * 1000), c.Text);
            Assert.Equal(cues.OrderBy(c => c.Start).Select(Ms), back.Select(Ms));
        }
    }
}
