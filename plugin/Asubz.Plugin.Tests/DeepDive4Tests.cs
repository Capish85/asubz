using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

/// <summary>Deep-dive run 4: SubtitleGenerator.ProcessAsync.</summary>
[Collection("Plugin.Instance")]
public class DeepDive4Tests
{
    [Fact]
    public async Task A_subtitle_the_user_deleted_is_not_made_again_by_ProcessAsync()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-dd4").FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "not really a video");
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
            { new() { Type = MediaStreamType.Audio, Index = 1, Channels = 2, IsDefault = true, Language = "eng" } });
        var enc = new Mock<IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns("ffmpeg");
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        // nothing listens on port 9: if the item were processed, extraction or the engine call would fail loudly
        var cfg = new PluginConfiguration { GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false, UseRemoteEngine = true, EngineUrl = "http://127.0.0.1:9" };
        PluginWiringTests.EnsurePlugin(cfg);
        var gen = new SubtitleGenerator(src.Object, enc.Object, http.Object, NullLogger<SubtitleGenerator>.Instance);

        var srt = SubtitleNaming.PathFor(media, "en", cfg.TagGeneratedFiles);
        File.WriteAllText(srt, "1\n00:00:00,000 --> 00:00:01,000\nHi\n");
        gen.Generated.Record(srt, media, "en", File.ReadAllText(srt));
        File.Delete(srt);   // the user removed it

        Assert.Empty(gen.Missing(item, cfg));
        Assert.False(await gen.ProcessAsync(item, gen.CreateEngine(cfg), null, CancellationToken.None));
        Assert.False(gen.Failures.Snapshot().ContainsKey(media));
        Assert.False(File.Exists(srt));
    }
}
