using Asubz.Plugin.Services;
using Xunit;

/// <summary>2 Jan 2027: translations made from a video's own English subtitles are found by "Check and remake
/// subtitles" when Asubz transcribes the video's speech, so the set is made again from Asubz's own English.</summary>
public class TranslatedFromVideoSubtitlesTests
{
    private static (GeneratedStore Store, QualityStore Quality, string Media, Dictionary<string, string> Subs) Made(string source)
    {
        var dir = Directory.CreateTempSubdirectory("asubz-tfv").FullName;
        var media = Path.Combine(dir, "Film (2026).mkv"); File.WriteAllText(media, "video");
        var state = Directory.CreateTempSubdirectory("asubz-tfv-state").FullName;
        var store = new GeneratedStore(state);
        var subs = new Dictionary<string, string>();
        foreach (var l in new[] { "sv", "es" })
        {
            var p = SubtitleNaming.PathFor(media, l, true);
            File.WriteAllText(p, $"1\n00:00:01,000 --> 00:00:02,000\n{l}\n");
            store.Record(p, media, l, File.ReadAllText(p));
            subs[l] = p;
        }
        var quality = new QualityStore(state);
        quality.Set(media, new QualityStore.Entry { Name = "Film", Source = source, Words = 0 });
        return (store, quality, media, subs);
    }

    [Fact]
    public void Translations_from_the_videos_subtitles_are_found_when_the_speech_is_transcribed()
    {
        var (store, quality, media, subs) = Made("subtitles");
        var found = SubtitleCheck.TranslatedFromVideoSubtitles(store, quality, _ => true);
        Assert.Equal(new[] { subs["es"], subs["sv"] }.OrderBy(x => x), found.Select(f => f.Subtitle).OrderBy(x => x));
        Assert.All(found, f => Assert.Equal(media, f.Media));
        Assert.Empty(SubtitleCheck.TranslatedFromVideoSubtitles(store, quality, _ => false));   // speech Asubz can't transcribe
    }

    [Fact]
    public void Transcribed_sets_and_edited_files_are_left()
    {
        var (store, quality, _, _) = Made("transcribed");
        Assert.Empty(SubtitleCheck.TranslatedFromVideoSubtitles(store, quality, _ => true));
        var (store2, quality2, _, subs2) = Made("subtitles");
        File.AppendAllText(subs2["sv"], "\n2\n00:00:03,000 --> 00:00:04,000\nmy fix\n");   // the user's edit
        Assert.Equal(new[] { subs2["es"] }, SubtitleCheck.TranslatedFromVideoSubtitles(store2, quality2, _ => true).Select(f => f.Subtitle));
    }
}
