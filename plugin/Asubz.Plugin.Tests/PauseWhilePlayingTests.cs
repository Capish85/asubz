using System.IO.Pipes;
using Asubz.Plugin.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using MediaType = Jellyfin.Data.Enums.MediaType;

/// <summary>Run 54: pause while playing also stops an audio read already under way, a vanished player doesn't hold
/// the work up, and a stopped ffmpeg's half-written file can be deleted at once.</summary>
public class PauseWhilePlayingTests
{
    [Fact]
    public void Only_a_video_playing_and_reporting_counts_as_watching()
    {
        var now = DateTime.UtcNow;
        Assert.True(WorkGate.IsWatching(MediaType.Video, false, now.AddSeconds(-10), now));
        Assert.False(WorkGate.IsWatching(MediaType.Video, true, now.AddSeconds(-10), now));      // paused
        Assert.False(WorkGate.IsWatching(MediaType.Audio, false, now.AddSeconds(-10), now));     // music
        Assert.False(WorkGate.IsWatching(null, false, now, now));                               // nothing playing
        Assert.False(WorkGate.IsWatching(MediaType.Video, false, now.AddMinutes(-11), now));     // player gone silent
    }

    /// <summary>An endless, slow source like a busy network share: a WAV header claiming hours, then silence trickling in.</summary>
    private static (string Path, CancellationTokenSource Stop) EndlessPipe()
    {
        var name = "asubz-test-" + Guid.NewGuid().ToString("N");
        var stop = new CancellationTokenSource();
        // created before ffmpeg starts: made inside the task, ffmpeg sometimes looked for it first (run 195, as run 178)
        var server = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        _ = Task.Run(async () =>
        {
            await using var pipe = server;
            await pipe.WaitForConnectionAsync(stop.Token);
            var h = new byte[44];
            "RIFF"u8.CopyTo(h); BitConverter.GetBytes(int.MaxValue).CopyTo(h, 4); "WAVEfmt "u8.CopyTo(h.AsSpan(8));
            BitConverter.GetBytes(16).CopyTo(h, 16); BitConverter.GetBytes((short)1).CopyTo(h, 20); BitConverter.GetBytes((short)1).CopyTo(h, 22);
            BitConverter.GetBytes(16000).CopyTo(h, 24); BitConverter.GetBytes(32000).CopyTo(h, 28); BitConverter.GetBytes((short)2).CopyTo(h, 32);
            BitConverter.GetBytes((short)16).CopyTo(h, 34); "data"u8.CopyTo(h.AsSpan(36)); BitConverter.GetBytes(int.MaxValue - 36).CopyTo(h, 40);
            try
            {
                await pipe.WriteAsync(h, stop.Token);
                var chunk = new byte[32000];
                while (!stop.IsCancellationRequested) { await pipe.WriteAsync(chunk, stop.Token); await Task.Delay(100, stop.Token); }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException) { }   // ffmpeg killed, or test over
        });
        return (@"\\.\pipe\" + name, stop);
    }

    [FfmpegFact]
    public async Task A_running_audio_read_stops_when_someone_starts_watching()
    {
        if (!OperatingSystem.IsWindows()) return;   // the endless source is a Windows named pipe
        var (src, stop) = EndlessPipe();
        var wav = Path.Combine(Path.GetTempPath(), $"asubz-yield-{Guid.NewGuid():N}.wav");
        var watching = false;
        _ = Task.Delay(1500).ContinueWith(_ => watching = true);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<YieldException>(() => new AudioExtractor("ffmpeg", NullLogger.Instance).ExtractAsync(src, 0, 1, wav, CancellationToken.None, () => watching));
        Assert.InRange(sw.Elapsed.TotalSeconds, 1, 15);
        Assert.True(SubtitleGenerator.TryDelete(wav));   // ffmpeg has exited: its file can be removed
        stop.Cancel();
    }

    [FfmpegFact]
    public async Task A_cancelled_audio_read_leaves_a_file_that_can_be_deleted()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (src, stop) = EndlessPipe();
        var wav = Path.Combine(Path.GetTempPath(), $"asubz-cancel-{Guid.NewGuid():N}.wav");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new AudioExtractor("ffmpeg", NullLogger.Instance).ExtractAsync(src, 0, 1, wav, cts.Token));
        Assert.True(SubtitleGenerator.TryDelete(wav));
        stop.Cancel();
    }
}

/// <summary>Run 54: a video offered before Jellyfin has read its streams is "not ready", not a failure.</summary>
[Collection("Plugin.Instance")]
public class NotReadyTests
{
    [Fact]
    public async Task A_video_with_streams_but_no_audio_is_not_read_again()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-noaudio").FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "silent film");
        var item = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaBrowser.Model.Entities.MediaStream>
            { new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Video, Index = 0 } });
        var enc = new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns("ffmpeg");
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false };
        PluginWiringTests.EnsurePlugin(cfg);
        var gen = new SubtitleGenerator(src.Object, enc.Object, new Moq.Mock<IHttpClientFactory>().Object, NullLogger<SubtitleGenerator>.Instance);
        var e = await Assert.ThrowsAsync<ItemNotReadyException>(() => gen.ProcessAsync(item, null, null, CancellationToken.None));
        Assert.False(e.Unread);   // Jellyfin has read it: reading again wouldn't add audio
    }

    [Fact]
    public async Task A_video_without_streams_yet_is_not_ready_and_not_a_failure()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-notready").FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.WriteAllText(media, "just arrived");
        var item = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaBrowser.Model.Entities.MediaStream>());
        var enc = new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns("ffmpeg");
        var http = new Moq.Mock<IHttpClientFactory>();
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { GenerateEnglish = true, GenerateSwedish = false, GenerateSpanish = false };
        PluginWiringTests.EnsurePlugin(cfg);
        var gen = new SubtitleGenerator(src.Object, enc.Object, http.Object, NullLogger<SubtitleGenerator>.Instance);

        var e = await Assert.ThrowsAsync<ItemNotReadyException>(() => gen.ProcessAsync(item, null, null, CancellationToken.None));
        Assert.True(e.Unread);   // run 264: no streams at all, so Jellyfin is asked to read the file again
        Assert.False(gen.Failures.Snapshot().ContainsKey(media));
        Assert.False(gen.Failures.ShouldSkip(media));
    }
}

public class TryDeleteTests
{
    [Fact]
    public async Task A_file_held_for_a_moment_is_still_deleted()
    {
        var f = Path.Combine(Path.GetTempPath(), $"asubz-held-{Guid.NewGuid():N}.wav");
        var held = new FileStream(f, FileMode.Create, FileAccess.Write, FileShare.None);   // like a scanner briefly holding it
        var release = Task.Delay(600).ContinueWith(_ => held.Dispose());
        Assert.True(SubtitleGenerator.TryDelete(f));
        await release;
        Assert.False(File.Exists(f));
        Assert.True(SubtitleGenerator.TryDelete(f));   // already gone: fine
    }
}

/// <summary>Run 56: reading the video's own English subtitles (a whole-file read for an embedded track) steps aside too.</summary>
public class SubtitleReadYieldTests
{
    [FfmpegFact]
    public async Task A_running_subtitle_read_stops_when_someone_starts_watching()
    {
        if (!OperatingSystem.IsWindows()) return;
        var name = $"asubz-test-{Guid.NewGuid():N}.ass";
        using var stop = new CancellationTokenSource();
        // made before the read starts: created inside the task, under load ffmpeg sometimes looked for it first, found
        // nothing and the read ended at once without a yield (flaky after run 177)
        var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var server = Task.Run(async () =>
        {
            await using var _ = pipe;
            await pipe.WaitForConnectionAsync(stop.Token);
            try
            {
                await pipe.WriteAsync(System.Text.Encoding.UTF8.GetBytes(
                    "[Script Info]\nScriptType: v4.00+\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n"), stop.Token);
                for (var i = 0; !stop.IsCancellationRequested; i++)
                {
                    await pipe.WriteAsync(System.Text.Encoding.UTF8.GetBytes($"Dialogue: 0,0:00:{i % 60:00}.00,0:00:{i % 60:00}.50,Default,,0,0,0,,Line {i}\n"), stop.Token);
                    await Task.Delay(100, stop.Token);
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException) { }
        });
        var old = EnglishText.Reader.YieldCheck;
        EnglishText.Reader.YieldCheck = TimeSpan.FromMilliseconds(200);
        try
        {
            var watching = false;
            _ = Task.Delay(1500).ContinueWith(_ => watching = true);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var reader = new EnglishText.Reader("ffmpeg", Path.GetTempPath());
            await Assert.ThrowsAsync<YieldException>(() => reader.ReadAsync("unused.mkv", new EnglishText(null, @"\\.\pipe\" + name, "English", false),
                null, CancellationToken.None, () => watching));
            Assert.InRange(sw.Elapsed.TotalSeconds, 1, 15);
        }
        finally { EnglishText.Reader.YieldCheck = old; stop.Cancel(); }
    }
}

/// <summary>Run 58: a video Jellyfin hasn't read yet goes back to the end of the queue instead of holding it up.</summary>
[Collection("Plugin.Instance")]
public class RequeueTests
{
    [Fact]
    public void A_requeued_item_is_queued_once()
    {
        PluginWiringTests.EnsurePlugin(new Asubz.Plugin.Configuration.PluginConfiguration());
        var gen = new SubtitleGenerator(new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>().Object,
            new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>().Object, new Moq.Mock<IHttpClientFactory>().Object, NullLogger<SubtitleGenerator>.Instance);
        var ap = new AutoProcessor(new Moq.Mock<MediaBrowser.Controller.Library.ILibraryManager>().Object, gen, null!, null!, NullLogger<AutoProcessor>.Instance);
        var id = Guid.NewGuid();
        Assert.True(ap.Requeue(id, DateTime.UtcNow.AddMinutes(2)));
        Assert.False(ap.Requeue(id, DateTime.UtcNow.AddMinutes(2)));   // already waiting: not twice
        Assert.Equal(1, ap.QueuedCount);
    }

    [Fact]
    public async Task While_the_engine_is_down_an_item_is_queued_again_until_the_limit()
    {
        PluginWiringTests.EnsurePlugin(new Asubz.Plugin.Configuration.PluginConfiguration());
        var gen = new SubtitleGenerator(new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>().Object,
            new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>().Object, new Moq.Mock<IHttpClientFactory>().Object, NullLogger<SubtitleGenerator>.Instance);
        var lib = new Moq.Mock<MediaBrowser.Controller.Library.ILibraryManager>();
        var ap = new AutoProcessor(lib.Object, gen, null!, null!, NullLogger<AutoProcessor>.Instance);
        var id = Guid.NewGuid();
        ap.EngineDown(id, "/m/Film.mkv", "the engine is unreachable");
        Assert.Equal(1, ap.QueuedCount);   // kept, not "left for the scheduled task"
        // the queue isn't running in this test: take it back out the way the worker would, then report it down again
        for (var i = 2; i < AutoProcessor.EngineAttempts; i++)
        {
            Unqueue(ap, id);
            ap.EngineDown(id, "/m/Film.mkv", "the engine is unreachable");
            Assert.Equal(1, ap.QueuedCount);
        }
        Unqueue(ap, id);
        ap.EngineDown(id, "/m/Film.mkv", "the engine is unreachable");   // the 36th: given up
        Assert.Equal(0, ap.QueuedCount);
        ap.EngineDown(id, "/m/Film.mkv", "the engine is unreachable");   // counting starts over afterwards
        Assert.Equal(1, ap.QueuedCount);
        await Task.CompletedTask;
    }

    private static void Unqueue(AutoProcessor ap, Guid id)
    {
        var f = typeof(AutoProcessor).GetField("_queued", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var lockObj = typeof(AutoProcessor).GetField("_burstLock", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(ap)!;
        lock (lockObj) ((HashSet<Guid>)f.GetValue(ap)!).Remove(id);
    }
}
