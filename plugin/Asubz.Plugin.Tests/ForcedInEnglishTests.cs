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
}
