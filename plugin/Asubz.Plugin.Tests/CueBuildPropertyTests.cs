using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 248: transcribed words to cues, and cue ends moved to shot changes, on random input.</summary>
public class CueBuildPropertyTests
{
    private static readonly string[] Vocab = { "where", "are", "you", "going?", "I", "don't", "know.", "The", "station,", "is", "closed!", "Hmm.", "-", "Okay", "extraordinarily", "a" };

    private static List<Word> Words(Random rnd)
    {
        var t = rnd.NextDouble() * 5;
        var res = new List<Word>();
        for (var i = rnd.Next(1, 200); i > 0; i--)
        {
            t += rnd.Next(10) == 0 ? rnd.NextDouble() * 4 : rnd.NextDouble() * 0.15;
            var len = 0.05 + rnd.NextDouble() * 0.6;
            res.Add(new Word(Math.Round(t, 3), Math.Round(t + len, 3), Vocab[rnd.Next(Vocab.Length)]));
            t += len;
        }
        return res;
    }

    [Fact]
    public void Built_cues_keep_every_word_in_order_without_overlap()
    {
        var rnd = new Random(248);
        for (var run = 0; run < 3000; run++)
        {
            var words = Words(rnd);
            var cues = CueBuilder.Build(words);
            Assert.Equal(words.Select(w => w.Text), cues.SelectMany(c => c.Text.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries)));
            for (var i = 0; i < cues.Count; i++)
            {
                Assert.True(cues[i].End > cues[i].Start, $"{cues[i].Start}-{cues[i].End}");
                Assert.True(cues[i].Start >= 0);
                Assert.True(cues[i].Text.Count(c => c == '\n') <= 1, cues[i].Text);
                Assert.All(cues[i].Text.Split('\n'), l => Assert.True(l.Length <= CueBuilder.MaxCharsLine + (l.StartsWith("- ") ? CueBuilder.SpeakerSlack : 0), cues[i].Text));
                Assert.True(cues[i].End - cues[i].Start <= CueBuilder.MaxDur + 1e-9, $"{cues[i].End - cues[i].Start:F2} s: {cues[i].Text}");
                if (i > 0) Assert.True(cues[i].Start >= cues[i - 1].End - 1e-9, $"overlap at {cues[i].Start}: {cues[i - 1].End}");
            }
        }
    }

    [Fact]
    public void Snapping_to_shot_changes_never_makes_overlaps_or_short_cues()
    {
        var rnd = new Random(2481);
        for (var run = 0; run < 3000; run++)
        {
            var cues = CueBuilder.Build(Words(rnd));
            if (cues.Count == 0) continue;
            var end = cues[^1].End + 5;
            var cuts = Enumerable.Range(0, rnd.Next(0, 200)).Select(_ => Math.Round(rnd.NextDouble() * end, 3)).ToList();
            var snapped = ShotChanges.Snap(cues, cuts);
            Assert.Equal(cues.Count, snapped.Count);
            for (var i = 0; i < snapped.Count; i++)
            {
                Assert.Equal(cues[i].Start, snapped[i].Start);
                Assert.Equal(cues[i].Text, snapped[i].Text);
                var before = cues[i].End - cues[i].Start;
                Assert.True(snapped[i].End - snapped[i].Start >= Math.Min(before, CueBuilder.MinDur) - 1e-9, $"shortened {before} → {snapped[i].End - snapped[i].Start}");
                if (i + 1 < snapped.Count) Assert.True(snapped[i].End <= snapped[i + 1].Start + 1e-9 || snapped[i].End <= cues[i].End, "runs into the next");
            }
        }
    }
}
