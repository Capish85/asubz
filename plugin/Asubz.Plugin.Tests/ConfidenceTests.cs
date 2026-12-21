using Asubz.Plugin.Local;
using Xunit;

/// <summary>The per-token probability behind the confidence logged for each video.</summary>
public class ConfidenceTests
{
    [Fact]
    public void Softmax_over_the_vocabulary_part_of_the_logits()
    {
        // vocabulary logits [2, 0, 0] then duration logits that must not count
        var outs = new float[] { 2f, 0f, 0f, 50f, 50f };
        var p = ParakeetTdt.Softmax(outs, 0, 3, 0);
        Assert.Equal(Math.Exp(2) / (Math.Exp(2) + 2), p, 6);
        Assert.Equal(1.0, Enumerable.Range(0, 3).Sum(i => ParakeetTdt.Softmax(outs, 0, 3, i)), 6);
        Assert.Equal(1.0 / 3, ParakeetTdt.Softmax(new float[] { 900f, 900f, 900f }, 0, 3, 1), 6);   // large logits stay finite
    }

    [Fact]
    public void Tokens_default_to_certain() => Assert.Equal(1, new ParakeetTdt.Token("a", 0, 1).Prob);
}
