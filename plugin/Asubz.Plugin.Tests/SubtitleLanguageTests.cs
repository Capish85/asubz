using Asubz.Plugin.Local;
using Xunit;

/// <summary>Run 290: a video's own English subtitles were set aside as "not English" on capitals alone.</summary>
public class SubtitleLanguageTests
{
    private static string File(IEnumerable<string> lines) =>
        Srt.Write(lines.Select((l, i) => new Cue(i * 3.0, i * 3.0 + 2, l)).ToList());

    [Fact]
    public void English_full_of_names_and_without_full_stops_is_still_English()
    {
        // a spoof comedy's lines: names everywhere, no full stops at line ends (each next line counts as mid-sentence)
        var lines = Enumerable.Range(0, 60).Select(i => (i % 4) switch
        {
            0 => "Frank Drebin, Police Squad",
            1 => "Jane told me you were in Los Angeles with Ed",
            2 => "Nordberg is in the hospital and he wants to see you",
            _ => "It's the Academy Awards, Frank, you can't go in there",
        });
        var srt = File(lines);
        Assert.True(LanguageCheck.TextLooksForeign(srt));         // the capitals alone said "foreign"
        Assert.False(LanguageCheck.SubtitlesLookForeign(srt));    // the common English words say English
    }

    [Fact]
    public void Another_language_spelled_as_English_is_still_set_aside()
    {
        var lines = Enumerable.Range(0, 60).Select(i => (i % 3) switch
        {
            0 => "Ore Wa Kaizoku Ou Ni Naru Otoko Da",
            1 => "Nakama Ga Iru Kara Tatakau Zo",
            _ => "Sugoi Naruto Kun Dattebayo Sasuke",
        });
        var srt = File(lines);
        Assert.True(LanguageCheck.SubtitlesLookForeign(srt));
        Assert.Equal(0, LanguageCheck.TextEnglishShare(srt)!.Value, 3);
    }

    [Fact]
    public void Ordinary_English_subtitles_pass_both_ways()
    {
        var lines = Enumerable.Range(0, 60).Select(i => (i % 3) switch
        {
            0 => "I don't know what you want from me.",
            1 => "We have to go back to the house.",
            _ => "Is that what you think? Well, it's not.",
        });
        var srt = File(lines);
        Assert.False(LanguageCheck.TextLooksForeign(srt));
        Assert.False(LanguageCheck.SubtitlesLookForeign(srt));
        Assert.InRange(LanguageCheck.TextEnglishShare(srt)!.Value, 0.3, 1);
    }
}
