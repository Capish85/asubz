using Asubz.Plugin.Local;
using Xunit;

/// <summary>Deep-dive run 3: guards around Opus-MT (cases taken from what the real models did).</summary>
public class DeepDive3Tests
{
    [Theory]
    [InlineData("Hmm.", true)] [InlineData("Mm-hmm.", true)] [InlineData("Uh-huh.", true)] [InlineData("Ha ha ha ha ha.", true)]
    [InlineData("♪ ♪", true)] [InlineData("AAAAAAH!", true)] [InlineData("La la la la.", true)] [InlineData("1, 2, 3.", true)]
    [InlineData("Ah!", true)] [InlineData("Ow, ow, ow!", true)]
    [InlineData("Oh.", false)] [InlineData("Huh?", false)] [InlineData("Okay.", false)] [InlineData("A man.", false)]
    [InlineData("Hmm. I don't know.", false)] [InlineData("Shh.", false)]
    public void Sounds_and_interjections_are_recognised(string text, bool nonSpeech) =>
        Assert.Equal(nonSpeech, OpusMtTranslator.IsNonSpeech(text));

    [Fact]
    public void Sounds_are_kept_and_never_sent_to_the_model()
    {
        var sent = new List<string>();
        var res = OpusMtTranslator.Guarded(new[] { "Hmm.", "♪ ♪", "Go home.", "" }, t => { sent.AddRange(t); return t.Select(_ => "Gå hem.").ToArray(); });
        Assert.Equal(new[] { "Hmm.", "♪ ♪", "Gå hem.", "" }, res);
        Assert.Equal(new[] { "Go home." }, sent);
    }

    [Fact]
    public void Each_dialogue_turn_is_translated_on_its_own()
    {
        var map = new Dictionary<string, string> { ["Where?"] = "Var?", ["Here."] = "Här." };
        var res = OpusMtTranslator.Guarded(new[] { "- Where? - Here." }, t => t.Select(x => map[x]).ToArray());
        Assert.Equal("- Var? - Här.", res[0]);
    }

    [Fact]
    public void Dialogue_turn_that_is_only_a_sound_is_kept()
    {
        var res = OpusMtTranslator.Guarded(new[] { "- Ready? - Mm-hmm." }, t => t.Select(_ => "Redo?").ToArray());
        Assert.Equal("- Redo? - Mm-hmm.", res[0]);
    }

    [Theory]
    [InlineData("- Herregud. - Vad är det?", "Jesus.", "Herregud.")]
    [InlineData("- Jag vet.", "I know.", "Jag vet.")]
    [InlineData("Jag var - ja - trött.", "I was - well - tired.", "Jag var - ja - trött.")]
    [InlineData("Hej-då.", "Bye-bye.", "Hej-då.")]
    public void Invented_dashes_and_turns_are_trimmed(string output, string source, string expected) =>
        Assert.Equal(expected, OpusMtTranslator.Clean(output, source));

    [Fact]
    public void Empty_model_output_for_a_turn_becomes_an_ellipsis_not_a_bare_dash()
    {
        var res = OpusMtTranslator.Guarded(new[] { "- Where? - Here." }, t => new[] { "Var?", "" });
        Assert.Equal("- Var? - …", res[0]);
    }

    [Fact]
    public void Cue_translation_keeps_a_cue_that_is_only_a_sound()
    {
        var cues = new List<Cue> { new(1, 2, "Hmm."), new(3, 5, "We should go.") };
        var res = CueTranslator.Translate(cues, t => OpusMtTranslator.Guarded(t, s => s.Select(_ => "Vi borde gå.").ToArray()));
        Assert.Equal(new[] { "Hmm.", "Vi borde gå." }, res.Select(c => c.Text));
    }

    [Fact]
    public void A_number_with_a_thousands_comma_is_not_cut_into_clauses()
    {
        // run 75: the clause retry split "10,000" into "10" and "000 dollars"
        var sent = new List<string>();
        var segs = new[] { "I owe him 10,000 dollars, and he wants all of it back tonight." };
        var outp = new[] { "Jag." };
        OpusMtTranslator.RetryDropped(segs, outp, t => { sent.AddRange(t); return t.ToArray(); });
        Assert.Equal(new[] { "I owe him 10,000 dollars", "and he wants all of it back tonight." }, sent);
    }

    [Fact]
    public void A_translation_that_reads_too_fast_stays_up_into_the_pause_but_not_onto_the_next_cue()
    {
        // run 77: Swedish and Spanish are longer than the English whose timing they keep
        var cues = new List<Cue>
        {
            new(10.0, 11.0, "Vi måste hitta henne innan solen går ner."),   // 41 chars: wants 2.4 s
            new(20.0, 21.0, "Det här tar längre tid än vi trodde."),        // pause after it is short
            new(21.5, 24.0, "Ja."),
        };
        CueTranslator.ReadingTime(cues);
        Assert.Equal(10.0 + 41 / CueBuilder.MaxCps, cues[0].End, 3);
        Assert.Equal(21.5 - CueBuilder.Gap, cues[1].End, 3);
        Assert.Equal(24.0, cues[2].End, 3);   // never shorter
    }

    [Fact]
    public void A_translation_still_too_fast_starts_a_little_earlier_but_not_into_the_previous_cue()
    {
        // run 78: no pause after it, a pause before it
        var cues = new List<Cue> { new(5.0, 6.0, "Ja."), new(10.0, 11.0, "Vi måste hitta henne innan solen går ner."), new(11.04, 13.0, "Nu.") };
        CueTranslator.ReadingTime(cues);
        Assert.Equal(10.0 - CueTranslator.EarlyMax, cues[1].Start, 3);
        Assert.Equal(11.0, cues[1].End, 3);
        var tight = new List<Cue> { new(5.0, 9.9, "Ja, ja."), new(10.0, 11.0, "Vi måste hitta henne innan solen går ner."), new(11.04, 13.0, "Nu.") };
        CueTranslator.ReadingTime(tight);
        Assert.Equal(9.9 + CueBuilder.Gap, tight[1].Start, 3);
    }

    [Fact]
    public void A_translation_too_long_for_two_lines_becomes_two_cues_one_after_the_other()
    {
        // run 80: 85-110 characters on one cue gave two lines of 43-55
        var text = "Det är ett engångserbjudande med 10 sekunders utgångsdatum, så det är bäst att du kommer till det.";
        var res = CueTranslator.SplitLong(new List<Cue> { new(10.0, 14.4, CueBuilder.Wrap(text)) });
        Assert.Equal(2, res.Count);
        Assert.All(res, c => Assert.All(c.Text.Split('\n'), l => Assert.True(l.Length <= CueBuilder.MaxCharsLine)));
        Assert.EndsWith(",", res[0].Text);   // cut after the comma
        Assert.Equal(text, res[0].Text.Replace('\n', ' ') + " " + res[1].Text.Replace('\n', ' '));
        Assert.Equal(10.0, res[0].Start); Assert.Equal(14.4, res[1].End);
        Assert.True(res[1].Start > res[0].End && res[0].End - res[0].Start >= CueBuilder.MinDur - 0.03);
        // too short to split: left as it is
        Assert.Single(CueTranslator.SplitLong(new List<Cue> { new(10.0, 11.5, CueBuilder.Wrap(text)) }));
    }
}
