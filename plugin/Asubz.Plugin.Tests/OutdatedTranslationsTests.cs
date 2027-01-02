using Asubz.Plugin.Services;
using MediaBrowser.Model.Entities;
using Xunit;

/// <summary>2 Jan 2027: "Generate now" on a film whose translations came from its own English track made only the
/// English from the speech; the translations are now made again with it.</summary>
[Collection("Plugin.Instance")]
public class OutdatedTranslationsTests
{
    [Fact]
    public void Translations_from_the_videos_english_are_remade_with_a_new_english()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-outdated").FullName;
        var media = Path.Combine(dir, "Film (2026).mkv"); File.WriteAllText(media, "video");
        var item = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = media };
        var streams = new List<MediaStream> { new() { Type = MediaStreamType.Audio, Index = 0, Channels = 6, Language = "eng" } };
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration();
        PluginWiringTests.EnsurePlugin(cfg);
        var gen = new SubtitleGenerator(new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>().Object,
            new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>().Object, new Moq.Mock<IHttpClientFactory>().Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SubtitleGenerator>.Instance);
        var subs = new Dictionary<string, string>();
        foreach (var l in new[] { "sv", "es" })
        {
            var p = SubtitleNaming.PathFor(media, l, true); subs[l] = p;
            File.WriteAllText(p, $"1\n00:00:01,000 --> 00:00:02,000\n{l}\n");
            gen.Generated.Record(p, media, l, File.ReadAllText(p));
        }
        gen.Quality.Set(media, new QualityStore.Entry { Name = "Film", Source = "subtitles" });

        Assert.Equal(new[] { "sv", "es" }, gen.Outdated(item, streams, cfg, new List<string> { "en" }));
        Assert.Empty(gen.Outdated(item, streams, cfg, new List<string> { "de" }));   // no new English made
        var japanese = new List<MediaStream> { new() { Type = MediaStreamType.Audio, Index = 0, Channels = 2, Language = "jpn" } };
        Assert.Empty(gen.Outdated(item, japanese, cfg, new List<string> { "en" }));   // the English comes from the same subtitles
        File.AppendAllText(subs["sv"], "\n2\n00:00:03,000 --> 00:00:04,000\nmy fix\n");   // the user's edit is kept
        Assert.Equal(new[] { "es" }, gen.Outdated(item, streams, cfg, new List<string> { "en" }));
        gen.Quality.Set(media, new QualityStore.Entry { Name = "Film", Source = "transcribed" });
        Assert.Empty(gen.Outdated(item, streams, cfg, new List<string> { "en" }));
    }
}
