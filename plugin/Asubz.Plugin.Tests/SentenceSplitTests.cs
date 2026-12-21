using Asubz.Plugin.Local;
using Xunit;

/// <summary>Opus-MT dropped a sentence from passages of two or more (run 32): each sentence goes to it alone.</summary>
public class SentenceSplitTests
{
    [Theory]
    [InlineData("Where are you going? I'm going to Karma.", new[] { "Where are you going?", "I'm going to Karma." })]
    [InlineData("Ah, sweet! That means he's gonna do all my work.", new[] { "Ah, sweet!", "That means he's gonna do all my work." })]
    [InlineData("Which would allow Dr. Grant to proceed.", new[] { "Which would allow Dr. Grant to proceed." })]
    [InlineData("C.A.R.L. said hi to the U.S. Army.", new[] { "C.A.R.L. said hi to the U.S. Army." })]
    [InlineData("It costs 3.5 million. Wow.", new[] { "It costs 3.5 million.", "Wow." })]
    [InlineData("Wait... what? No!", new[] { "Wait... what?", "No!" })]
    [InlineData("He said \"Go.\" Then he left.", new[] { "He said \"Go.\"", "Then he left." })]
    [InlineData("I was born in 1985. 20 years later, I moved.", new[] { "I was born in 1985.", "20 years later, I moved." })]
    [InlineData("so I said no. and he left", new[] { "so I said no. and he left" })]
    public void Splits_into_sentences(string text, string[] expected) => Assert.Equal(expected, OpusMtTranslator.Sentences(text));

    [Fact]
    public void Each_sentence_is_translated_alone_and_joined_back()
    {
        var map = new Dictionary<string, string> { ["Where are you going?"] = "Vart ska du?", ["I'm going to Karma."] = "Jag ska till Karma.", ["Here."] = "Här." };
        var sent = new List<string>();
        var res = OpusMtTranslator.Guarded(new[] { "Where are you going? I'm going to Karma.", "- Where are you going? - Here." },
            t => { sent.AddRange(t); return t.Select(x => map[x]).ToArray(); });
        Assert.Equal(new[] { "Vart ska du? Jag ska till Karma.", "- Vart ska du? - Här." }, res);
        Assert.Equal(4, sent.Count);
    }

    [Fact]
    public void An_interjection_between_sentences_stays_and_the_rest_is_translated()
    {
        var res = OpusMtTranslator.Guarded(new[] { "Hmm. Go home." }, t => t.Select(_ => "Gå hem.").ToArray());
        Assert.Equal("Hmm. Gå hem.", res[0]);
    }
}
