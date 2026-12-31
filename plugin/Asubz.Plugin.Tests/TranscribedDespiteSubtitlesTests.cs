using Asubz.Plugin.Services;
using Xunit;

/// <summary>Run 293: translations made from the speech though the video has its own English subtitles (set aside by the
/// misfiring check of versions up to 0.6.4.0) are found by "Check and remake subtitles".</summary>
public class TranscribedDespiteSubtitlesTests
{
    private static (GeneratedStore Store, QualityStore Quality, string Media, Dictionary<string, string> Subs) Made(string source)
    {
        var dir = Directory.CreateTempSubdirectory("asubz-tds").FullName;
        var media = Path.Combine(dir, "Show S09E05.mkv"); File.WriteAllText(media, "video");
        var state = Directory.CreateTempSubdirectory("asubz-tds-state").FullName;
        var store = new GeneratedStore(state);
        var subs = new Dictionary<string, string>();
        foreach (var l in new[] { "en", "sv", "es" })
        {
            var p = SubtitleNaming.PathFor(media, l, true);
            File.WriteAllText(p, $"1\n00:00:01,000 --> 00:00:02,000\n{l}\n");
            store.Record(p, media, l, File.ReadAllText(p));   // recorded with this test build's version
            subs[l] = p;
        }
        var quality = new QualityStore(state);
        quality.Set(media, new QualityStore.Entry { Name = "Show", Source = source, Words = 4000, UnsureShare = 0.03 });
        return (store, quality, media, subs);
    }

    private static readonly Version Next = new(0, 6, 5, 0);
    private static readonly Version Built = typeof(GeneratedStore).Assembly.GetName().Version!;

    [Fact]
    public void Translations_made_from_the_speech_are_found_when_the_video_has_english_subtitles()
    {
        Assert.True(Built <= SubtitleCheck.LanguageCheckFixedAfter);   // the test build counts as an old version
        var (store, quality, media, subs) = Made("transcribed");
        var found = SubtitleCheck.TranscribedDespiteSubtitles(store, quality, _ => true, Next);
        Assert.Equal(new[] { subs["es"], subs["sv"] }.OrderBy(x => x), found.Select(f => f.Subtitle).OrderBy(x => x));   // not the English one
        Assert.All(found, f => Assert.Equal(media, f.Media));
        Assert.Empty(SubtitleCheck.TranscribedDespiteSubtitles(store, quality, _ => false, Next));   // no English of its own
    }

    [Fact]
    public void Files_this_version_made_or_made_from_subtitles_are_left()
    {
        var (store, quality, _, _) = Made("transcribed");
        Assert.Empty(SubtitleCheck.TranscribedDespiteSubtitles(store, quality, _ => true, Built));   // made by the running version: never again
        var (store2, quality2, _, _) = Made("subtitles");
        Assert.Empty(SubtitleCheck.TranscribedDespiteSubtitles(store2, quality2, _ => true, Next));
    }

    [Theory]
    [InlineData("0.6.3.0", true)]
    [InlineData("0.6.4.0", true)]
    [InlineData("0.6.4.1", false)]
    [InlineData("0.6.5.0", false)]
    [InlineData(null, true)]
    public void Only_versions_with_the_misfiring_check_count(string? version, bool old) =>
        Assert.Equal(old, SubtitleCheck.MadeBeforeLanguageFix(new GeneratedStore.Entry { Version = version }, new Version(0, 7, 0, 0)));
}
