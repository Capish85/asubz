using System.Diagnostics;
using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

/// <summary>Jellyfin numbers a video's external subtitle files first and shifts the file's own streams up, so its
/// stream index is not ffmpeg's. Seen on the server: every episode with .srt files beside it failed with "Stream map
/// '0:3' matches no streams" or "Output file does not contain any stream" (a subtitle stream was mapped).</summary>
[Collection("Plugin.Instance")]
public class StreamNumberTests
{
    private static List<(int, bool)> Layout(params bool[] external) => external.Select((e, i) => (i, e)).ToList();

    [Fact]
    public void External_files_listed_first_shift_the_file_streams()
    {
        // South Park S01E02: .en.hi.srt and .sv.srt, then video, aac, ass in the file
        var sp = Layout(true, true, false, false, false);
        Assert.Equal(1, StreamPicker.FileIndex(3, sp));
        // Futurama S01E02: three .srt files, then video, aac, three subtitles
        Assert.Equal(1, StreamPicker.FileIndex(4, Layout(true, true, true, false, false, false, false, false)));
    }

    [Fact]
    public void External_files_listed_after_the_file_streams_change_nothing()
    {
        Assert.Equal(1, StreamPicker.FileIndex(1, Layout(false, false, false, true, true)));
        Assert.Equal(2, StreamPicker.FileIndex(2, Layout(false, false, false)));
    }

    [Fact]
    public void Failures_from_the_wrong_stream_number_are_forgotten_on_start()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-failstore").FullName;
        var store = new FailureStore(dir);
        store.RecordFailure("/tv/a.mkv", "ffmpeg failed (-22): Stream map '' matches no streams. To ignore this, add a trailing '?' to the map.");
        store.RecordFailure("/tv/b.mkv", "ffmpeg failed (-22): [out#0/wav @ 0000] Output file does not contain any stream Error opening output file");
        store.RecordFailure("/tv/c.mkv", "ffmpeg failed (1): Invalid data found when processing input");
        File.Delete(Path.Combine(dir, FailureStore.MigratedMarker));   // as 0.5.4 left it: no marker yet
        var again = new FailureStore(dir);
        Assert.Equal(new[] { "/tv/c.mkv" }, again.Snapshot().Keys);
        Assert.Equal(new[] { "/tv/c.mkv" }, new FailureStore(dir).Snapshot().Keys);   // saved

        // once only: a damaged file that fails the same way later is not cleared at every restart
        var store3 = new FailureStore(dir);
        store3.RecordFailure("/tv/d.mkv", "ffmpeg failed (-22): [in#0] invalid as first byte of an EBML number Output file does not contain any stream");
        Assert.Contains("/tv/d.mkv", new FailureStore(dir).Snapshot().Keys);
        Assert.True(File.Exists(Path.Combine(dir, FailureStore.MigratedMarker)));
    }

    [FfmpegFact]
    public async Task Audio_is_extracted_from_a_video_with_subtitle_files_beside_it()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-streams").FullName;
        var media = Path.Combine(dir, "Show S01E02.mkv");
        var psi = new ProcessStartInfo("ffmpeg") { WorkingDirectory = dir, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc=d=2:r=10", "-f", "lavfi", "-i", "sine=f=440:d=2",
                     "-map", "0:v", "-map", "1:a", "-c:v", "mpeg4", "-c:a", "aac", media })
            psi.ArgumentList.Add(a);
        using (var p = Process.Start(psi)!) { var err = p.StandardError.ReadToEnd(); p.WaitForExit(); Assert.True(p.ExitCode == 0, err); }
        File.WriteAllText(Path.Combine(dir, "Show S01E02.fr.srt"), "1\n00:00:00,000 --> 00:00:01,000\nBonjour\n");
        File.WriteAllText(Path.Combine(dir, "Show S01E02.de.srt"), "1\n00:00:00,000 --> 00:00:01,000\nHallo\n");

        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>   // as Jellyfin 10.9+ lists them
        {
            new() { Type = MediaStreamType.Subtitle, Index = 0, Language = "fre", IsExternal = true, Path = Path.Combine(dir, "Show S01E02.fr.srt") },
            new() { Type = MediaStreamType.Subtitle, Index = 1, Language = "ger", IsExternal = true, Path = Path.Combine(dir, "Show S01E02.de.srt") },
            new() { Type = MediaStreamType.Video, Index = 2 },
            new() { Type = MediaStreamType.Audio, Index = 3, Channels = 1, IsDefault = true, Language = "eng" },
        });
        var enc = new Mock<IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns("ffmpeg");
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        // nothing listens on port 9: reaching the engine means the audio was extracted
        var cfg = new PluginConfiguration { GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false, UseRemoteEngine = true, EngineUrl = "http://127.0.0.1:9" };
        PluginWiringTests.EnsurePlugin(cfg);
        using var gen = new SubtitleGenerator(src.Object, enc.Object, http.Object, NullLogger<SubtitleGenerator>.Instance);

        // before the fix: InvalidOperationException "ffmpeg failed (-22): Stream map '' matches no streams"
        await Assert.ThrowsAsync<EngineUnavailableException>(() => gen.ProcessAsync(item, gen.CreateEngine(cfg)!, null, CancellationToken.None));
    }
}
