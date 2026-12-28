using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 223: the forced track's lines (the foreign dialogue in English) went into the translations only.</summary>
public class ForcedInEnglishTests
{
    [Fact]
    public void The_English_file_has_the_forced_lines_in_start_order()
    {
        var transcript = new List<Cue> { new(1, 2, "Where is he?"), new(10, 11, "Let's go.") };
        var forced = new List<Cue> { new(5, 7, "The car is waiting outside.") };
        var srt = Srt.Write(SubtitleGenerator.EnglishFile(transcript, forced));
        Assert.Equal(new[] { "Where is he?", "The car is waiting outside.", "Let's go." }, Srt.Read(srt, sort: false).Select(c => c.Text));
    }

    [Fact]
    public void Without_a_forced_track_the_English_file_is_the_transcript()
    {
        var transcript = new List<Cue> { new(1, 2, "Where is he?") };
        Assert.Equal(transcript.Select(c => c.Text), SubtitleGenerator.EnglishFile(transcript, new List<Cue>()).Select(c => c.Text));
    }

    [Fact]   // run 224: a forced line the speech model heard as English was in the English file twice
    public void A_forced_line_already_heard_is_not_added_again()
    {
        var heard = new Cue(1, 3, "Where is he?");
        var foreign = new Cue(5, 7, "The car is waiting outside.");
        var forced = new List<Cue> { heard, foreign };
        var kept = new List<Word> { new(1.1, 1.4, "Where"), new(1.4, 1.6, "is"), new(1.6, 2.0, "he?") };
        var burned = BurnedIn.NotHeard(forced.Concat(new[] { new Cue(20, 21, "BURNED") }).ToList(), kept);
        Assert.Equal(new[] { foreign }, SubtitleGenerator.Kept(forced, burned));
    }
}
