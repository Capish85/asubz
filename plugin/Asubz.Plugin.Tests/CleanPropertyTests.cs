using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 246: randomized checks of subtitle cleaning and reading.</summary>
public class CleanPropertyTests
{
    private static readonly string[] Bits =
    {
        "Hello", "where", "are", "you?", "JOHN:", "- ", "-", ">>", "(door shuts)", "[laughs]", "<i>", "</i>", "<font color=\"red\">",
        "</font>", "{\\an8}", "{\\i1}", "\\N", "\\h", "♪", "#", "Mr.", "a.m.", "FBI", "OK", "it's", "I", "1984", "...", "…", "!", ",",
        "MAN ON RADIO:", "\n", "  ", "Dr. Smith", "St.", "u.s.", "TV", "o'clock", "- What?", "-Who?", "WAIT!", "NO.",
    };

    private static string Text(Random rnd) => string.Concat(Enumerable.Range(0, rnd.Next(1, 14)).Select(_ => Bits[rnd.Next(Bits.Length)] + " "));

    [Fact]
    public void Cleaning_twice_changes_nothing()
    {
        var rnd = new Random(246);
        for (var run = 0; run < 20000; run++)
        {
            var t = Text(rnd);
            foreach (var mixed in new[] { false, true })
            {
                var once = EnglishText.Clean(t, mixed);
                Assert.False(once.Contains("{\\") || once.Contains("\\N") || once.Contains("\\h") || System.Text.RegularExpressions.Regex.IsMatch(once, "</?(i|font)"), $"[{t}] → [{once}]");
                Assert.DoesNotContain("  ", once);
                Assert.True(EnglishText.Clean(once, mixed) == once, $"[{t}] → [{once}] → [{EnglishText.Clean(once, mixed)}]");
            }
        }
    }

    [Fact]
    public void Sentence_case_twice_changes_nothing()
    {
        var rnd = new Random(2461);
        for (var run = 0; run < 20000; run++)
        {
            var t = EnglishText.Clean(Text(rnd)).ToUpperInvariant();
            var once = EnglishText.SentenceCase(t, null);
            Assert.True(EnglishText.SentenceCase(once, null) == once, $"[{t}] → [{once}] → [{EnglishText.SentenceCase(once, null)}]");
        }
    }

    [Fact]
    public void Damaged_files_never_throw()
    {
        var rnd = new Random(2462);
        var good = "1\n00:00:01,000 --> 00:00:02,000\nHello.\n\n2\n00:00:03,500 --> 00:00:04,000\nBye.\n";
        for (var run = 0; run < 5000; run++)
        {
            var b = System.Text.Encoding.UTF8.GetBytes(good).ToList();
            for (var k = rnd.Next(1, 8); k > 0; k--)
                switch (rnd.Next(3))
                {
                    case 0: if (b.Count > 0) b.RemoveAt(rnd.Next(b.Count)); break;
                    case 1: b.Insert(rnd.Next(b.Count + 1), (byte)rnd.Next(256)); break;
                    default: if (b.Count > 0) b[rnd.Next(b.Count)] = (byte)rnd.Next(256); break;
                }
            var text = Srt.Decode(b.ToArray());
            var cues = Srt.Read(text);
            Srt.Read(text, sort: false);
            _ = Srt.Write(cues);
            _ = SubtitleCheck.Problem(new GeneratedStore.Entry { WrittenUtc = DateTime.UtcNow }, text);
            foreach (var c in cues) _ = EnglishText.Clean(c.Text);
        }
    }
}
