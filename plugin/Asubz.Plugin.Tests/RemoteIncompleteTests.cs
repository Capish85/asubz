using System.Diagnostics;
using Asubz.Plugin.Configuration;
using Asubz.Plugin.Local;
using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

/// <summary>Run 23's check for partly downloaded videos, now also before a video's audio goes to the GPU engine.</summary>
[Collection("Plugin.Instance")]
public class RemoteIncompleteTests
{
    private static string MakeVideo(string dir, double seconds)
    {
        var media = Path.Combine(dir, "Film.mkv");
        var psi = new ProcessStartInfo("ffmpeg") { WorkingDirectory = dir, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-v", "error", "-y", "-f", "lavfi", "-i", $"testsrc=d={seconds}:r=10", "-f", "lavfi", "-i", $"sine=f=440:d={seconds}",
                     "-map", "0:v", "-map", "1:a", "-c:v", "mpeg4", "-c:a", "aac", media })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!; var err = p.StandardError.ReadToEnd(); p.WaitForExit(); Assert.True(p.ExitCode == 0, err);
        return media;
    }

    [FfmpegFact]
    public async Task Flac_length_is_read_from_its_header()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-flac").FullName;
        var media = MakeVideo(dir, 3);
        var flac = Path.Combine(dir, "a.flac");
        await new AudioExtractor("ffmpeg", NullLogger.Instance).ExtractAsync(media, 1, 1, flac, CancellationToken.None);
        Assert.InRange(Flac.Seconds(flac)!.Value, 2.9, 3.2);
        var notFlac = Path.Combine(dir, "x.flac"); File.WriteAllText(notFlac, "not a flac file at all, no");
        Assert.Null(Flac.Seconds(notFlac));
    }

    [FfmpegFact]
    public async Task A_partly_downloaded_video_is_not_sent_to_the_engine()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-remote-cut").FullName;
        var media = MakeVideo(dir, 3);
        var item = new Movie { Id = Guid.NewGuid(), Path = media, RunTimeTicks = TimeSpan.FromMinutes(24).Ticks };   // the header says 24 min
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Index = 0 },
            new() { Type = MediaStreamType.Audio, Index = 1, Channels = 1, IsDefault = true, Language = "eng" },
        });
        var enc = new Mock<IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns("ffmpeg");
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        // nothing listens on port 9: reaching the engine would throw EngineUnavailableException
        var cfg = new PluginConfiguration { GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false, UseRemoteEngine = true, EngineUrl = "http://127.0.0.1:9" };
        PluginWiringTests.EnsurePlugin(cfg);
        using var gen = new SubtitleGenerator(src.Object, enc.Object, http.Object, NullLogger<SubtitleGenerator>.Instance);

        Assert.False(await gen.ProcessAsync(item, gen.CreateEngine(cfg)!, null, CancellationToken.None));
        Assert.StartsWith("the file looks incomplete", gen.Failures.Snapshot()[media].LastError);
        // run 270: an ordinary failure, not set aside at once (a read that broke off on the share looks the same)
        Assert.False(gen.Failures.ShouldSkip(media));
        for (var i = 1; i < FailureStore.MaxAttempts; i++)
            Assert.False(await gen.ProcessAsync(item, gen.CreateEngine(cfg)!, null, CancellationToken.None));
        Assert.True(gen.Failures.ShouldSkip(media));   // after three: left until the file changes
    }
}
