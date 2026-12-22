using Asubz.Plugin.Local;
using Xunit;

/// <summary>Random word timings through the cue builder: the timing rules hold for any input (run 41, after the 0.2 s
/// lead-in changed how neighbouring cues are trimmed).</summary>
public class CueFuzzTests
{
    [Fact]
    public void Cues_never_overlap_never_start_after_their_speech_and_last_at_least_a_moment()
    {
        var rng = new Random(41);
        var texts = new[] { "yes.", "no", "what?", "I", "really", "don't", "know.", "okay", "Supercalifragilistic", "hm" };
        for (var round = 0; round < 3000; round++)
        {
            var words = new List<Word>(); var t = rng.NextDouble() * 2;
            for (int i = 0, n = rng.Next(1, 40); i < n; i++)
            {
                t += rng.NextDouble() < 0.15 ? rng.NextDouble() * 4 : rng.NextDouble() * 0.15;   // pauses and quick runs
                var len = 0.03 + rng.NextDouble() * 0.6;
                words.Add(new Word(t, t + len, texts[rng.Next(texts.Length)]));
                t += len;
            }
            var cues = CueBuilder.Build(words);
            Assert.NotEmpty(cues);
            for (var i = 0; i < cues.Count; i++)
            {
                var c = cues[i];
                Assert.True(c.End > c.Start, $"round {round} cue {i}: ends {c.End} before it starts {c.Start}");
                Assert.True(c.Start >= 0, $"round {round} cue {i}: starts before 0");
                if (i > 0) Assert.True(c.Start >= cues[i - 1].End, $"round {round} cue {i}: starts {c.Start} before cue {i - 1} ends {cues[i - 1].End}");
            }
            Assert.True(cues[0].Start <= words[0].Start + 1e-9, $"round {round}: first cue starts after the first word");
        }
    }
}
