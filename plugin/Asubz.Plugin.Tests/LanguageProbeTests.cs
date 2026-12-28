using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 229: untagged Japanese episodes were transcribed whole before being skipped as not English.</summary>
public class LanguageProbeTests
{
    private static List<Word> Ws(string text) =>
        text.Split(' ').Select((t, i) => new Word(i * 0.5, i * 0.5 + 0.4, t)).ToList();

    [Fact]
    public void Japanese_script_in_the_sample_stops_the_video()
    {
        var words = Ws(string.Join(' ', Enumerable.Repeat("お前は 何を してる Naruto", 40)));
        Assert.Contains("doesn't sound like English", SubtitleGenerator.ProbeSaysForeign(words));
    }

    [Fact]
    public void English_or_a_few_foreign_words_go_on_to_the_whole_video()
    {
        Assert.Null(SubtitleGenerator.ProbeSaysForeign(Ws(string.Join(' ', Enumerable.Repeat("Where are you going tonight, Naruto?", 30)))));
        Assert.Null(SubtitleGenerator.ProbeSaysForeign(Ws("Hi.")));   // too few letters to say
        var mostlyEnglish = string.Join(' ', Enumerable.Repeat("I told you about the place we went to last summer", 20)) + " " + string.Join(' ', Enumerable.Repeat("さようなら", 8));
        Assert.Null(SubtitleGenerator.ProbeSaysForeign(Ws(mostlyEnglish)));   // a goodbye in Japanese: under twice the threshold
    }

    [Fact]
    public void Episodes_are_known_by_their_series_and_films_by_nothing()
    {
        var id = Guid.NewGuid();
        Assert.Equal(id, SubtitleGenerator.SeriesOf(new MediaBrowser.Controller.Entities.TV.Episode { SeriesId = id }));
        Assert.Null(SubtitleGenerator.SeriesOf(new MediaBrowser.Controller.Entities.TV.Episode()));
        Assert.Null(SubtitleGenerator.SeriesOf(new MediaBrowser.Controller.Entities.Movies.Movie()));
    }

    [Fact]
    public void Only_ten_minutes_or_more_is_sampled()
    {
        Assert.Null(SubtitleGenerator.ProbeSlice(new short[16000 * 599]));
        var s = SubtitleGenerator.ProbeSlice(new short[16000 * 2400])!;
        Assert.Equal(16000 * 180, s.Length);
    }
}
