using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

/// <summary>Run 251: a video skipped by the other worker while this one waited at the gate was done again.</summary>
[Collection("Plugin.Instance")]   // sets the global settings (run 268: outside the collection it raced the queue tests)
public class GateSkipTests
{
    [Fact]
    public async Task A_video_skipped_while_waiting_is_not_done_again()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-gate").FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "not really a video");
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
            { new() { Type = MediaStreamType.Audio, Index = 1, Channels = 2, IsDefault = true, Language = "eng" } });
        var enc = new Mock<IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns("ffmpeg");
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        // nothing listens on port 9: if the video were done, the engine call would fail loudly
        var cfg = new PluginConfiguration { GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false, UseRemoteEngine = true, EngineUrl = "http://127.0.0.1:9" };
        PluginWiringTests.EnsurePlugin(cfg);
        var gen = new SubtitleGenerator(src.Object, enc.Object, http.Object, NullLogger<SubtitleGenerator>.Instance);

        var gate = (SemaphoreSlim)typeof(SubtitleGenerator).GetField("_gate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(gen)!;
        await gate.WaitAsync();   // the other worker is busy
        var waiting = gen.ProcessAsync(item, gen.CreateEngine(cfg), null, CancellationToken.None);
        await Task.Delay(200);
        gen.Failures.RecordPermanent(media, "there is no speech in it");   // what the other worker found
        gate.Release();
        Assert.False(await waiting);
        Assert.Equal("there is no speech in it", gen.Failures.Snapshot()[media].LastError);
    }
}
