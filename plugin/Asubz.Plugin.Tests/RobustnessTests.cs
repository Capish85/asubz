using System.Net;
using System.Security.Cryptography;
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

public class StreamLanguageTests
{
    [Fact]
    public void English_track_is_preferred_over_a_default_dub_for_the_built_in_engine()
    {
        var dub = new AudioCandidate(1, "ger", 6, true, null, false);
        var original = new AudioCandidate(2, "eng", 6, false, null, false);
        Assert.Equal(1, StreamPicker.Pick(new[] { dub, original })!.Index);          // remote engine: default track
        Assert.Equal(2, StreamPicker.Pick(new[] { dub, original }, "en")!.Index);    // built-in: English
    }

    [Theory]
    [InlineData(null, true)] [InlineData("und", true)] [InlineData("", true)] [InlineData("eng", false)] [InlineData("swe", false)]
    public void Unknown_language_tags(string? tag, bool unknown) =>
        Assert.Equal(unknown, StreamPicker.LanguageUnknown(new AudioCandidate(0, tag, 2, true, null, false)));

    [Fact]
    public void Permanent_skip_holds_until_the_file_changes()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var media = Path.Combine(dir, "F.mkv"); File.WriteAllText(media, "x");
        var store = new FailureStore(Path.Combine(dir, "s"));
        store.RecordPermanent(media, "no speech found");
        Assert.True(store.ShouldSkip(media));
        var reloaded = new FailureStore(Path.Combine(dir, "s"));
        Assert.True(reloaded.ShouldSkip(media));
        // names differing only in case are one file on Windows/macOS, two on Linux
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) Assert.True(reloaded.ShouldSkip(media.ToUpperInvariant()));
        else Assert.False(reloaded.ShouldSkip(media.ToUpperInvariant()));
        File.AppendAllText(media, "y");
        Assert.False(store.ShouldSkip(media));
    }
}

[Collection("Plugin.Instance")]
public class BuiltInSkipTests
{
    [Fact]
    public async Task Non_english_audio_is_skipped_not_transcribed()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-lang").FullName;
        var media = Path.Combine(dir, "Svensk film.mkv"); File.WriteAllText(media, "not really a video");
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Audio, Index = 1, Channels = 2, IsDefault = true, Language = "swe" },
        });
        PluginWiringTests.EnsurePlugin(new PluginConfiguration());
        var gen = new SubtitleGenerator(src.Object, new Mock<IMediaEncoder>().Object, new Mock<IHttpClientFactory>().Object, NullLogger<SubtitleGenerator>.Instance);

        Assert.False(await gen.ProcessAsync(item, null, null, CancellationToken.None));
        Assert.True(gen.Failures.ShouldSkip(media));
        Assert.Contains("swe", gen.Failures.Snapshot()[media].LastError);
        Assert.Empty(Directory.GetFiles(dir, "*.srt"));
    }
}

public class LongSpeechCutTests
{
    [Fact]
    public void Long_unbroken_speech_is_cut_at_the_quietest_window()
    {
        var probs = Enumerable.Repeat(0.9f, 16000 * 130 / 512 + 1).ToArray();
        var quiet = (int)(37.3 * 16000 / 512);
        probs[quiet] = 0.05f;                                   // a breath at 37.3 s
        var r = LocalTranscriber.Regions(new[] { (0, 16000 * 130) }, probs: probs);
        Assert.InRange(r[0].B, 37.25, 37.35);
        Assert.True(r.All(x => x.B - x.A <= 50.0 + 1e-9));
        Assert.Equal(130.0, r[^1].B, 6);
        for (var i = 1; i < r.Count; i++) Assert.Equal(r[i - 1].B, r[i].A, 9);
    }
}

public class EngineClientErrorTests
{
    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(f(r));
    }

    private static EngineClient Client(Func<HttpRequestMessage, HttpResponseMessage> f) =>
        new(new HttpClient(new Stub(f)), "http://engine:8765", "wrong", NullLogger.Instance);

    [Fact]
    public async Task Rejected_key_is_an_outage_not_a_media_failure()
    {
        var c = Client(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var e = await Assert.ThrowsAsync<EngineUnavailableException>(() => c.GetStatusAsync("x", CancellationToken.None));
        Assert.Contains("API key", e.Message);
    }

    [Fact]
    public async Task Lost_job_is_an_outage()
    {
        var c = Client(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        await Assert.ThrowsAsync<EngineUnavailableException>(() => c.GetSrtAsync("x", "en", CancellationToken.None));
    }

    [Fact]
    public async Task Health_check_reports_a_rejected_key()
    {
        var c = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true,\"key_ok\":false}") });
        var (ok, problem) = await c.CheckAsync(CancellationToken.None);
        Assert.False(ok);
        Assert.Contains("API key", problem);
        var old = Client(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") });
        Assert.True((await old.CheckAsync(CancellationToken.None)).Ok);   // engines without key_ok
    }
}

public class ModelDownloadTests
{
    /// <summary>Serves a file with HTTP Range support; the first response stops sending halfway and never closes.</summary>
    private sealed class FlakyServer(byte[] data) : HttpMessageHandler
    {
        public int Requests;
        public List<long> RangeStarts = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var n = Interlocked.Increment(ref Requests);
            var from = r.Headers.Range?.Ranges.First().From ?? 0;
            RangeStarts.Add(from);
            var body = data.AsMemory((int)from).ToArray();
            Stream s = n == 1 ? new StallingStream(body[..(body.Length / 2)]) : new MemoryStream(body);
            var resp = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new StreamContent(s) };
            return Task.FromResult(resp);
        }
    }

    private sealed class StallingStream(byte[] head) : Stream
    {
        private int _pos;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_pos < head.Length)
            {
                var n = Math.Min(buffer.Length, head.Length - _pos);
                head.AsMemory(_pos, n).CopyTo(buffer); _pos += n; return n;
            }
            await Task.Delay(Timeout.Infinite, ct);   // the connection hangs
            return 0;
        }
        public override int Read(byte[] b, int o, int c) => ReadAsync(b.AsMemory(o, c)).AsTask().GetAwaiter().GetResult();
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Stalled_download_times_out_and_resumes_where_it_stopped()
    {
        var data = new byte[3_000_000]; new Random(1).NextBytes(data);
        var file = new ModelStore.ModelFile("encoder-model.int8.onnx", data.Length, Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant());
        var server = new FlakyServer(data);
        var root = Directory.CreateTempSubdirectory("asubz-models").FullName;
        var store = new ModelStore(root, new HttpClient(server) { Timeout = Timeout.InfiniteTimeSpan }, NullLogger.Instance, new[] { file }, "http://models/")
        {
            StallTimeout = TimeSpan.FromMilliseconds(300),
        };

        var dir = await store.EnsureParakeetAsync(null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dir, file.Name)));
        Assert.Equal(2, server.Requests);
        Assert.Equal(data.Length / 2, server.RangeStarts[1]);   // resumed, not restarted
        Assert.True(store.IsReady());
    }
}
