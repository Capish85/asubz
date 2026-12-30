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
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { TranscribeOtherLanguages = false });   // run 119: else transcribed
        var gen = new SubtitleGenerator(src.Object, new Mock<IMediaEncoder>().Object, new Mock<IHttpClientFactory>().Object, NullLogger<SubtitleGenerator>.Instance);

        Assert.False(await gen.ProcessAsync(item, null, null, CancellationToken.None));
        Assert.True(gen.Failures.ShouldSkip(media));
        Assert.Contains("swe", gen.Failures.Snapshot()[media].LastError);
        Assert.Empty(Directory.GetFiles(dir, "*.srt"));
    }

    [Fact]
    public async Task Speech_in_a_language_not_transcribed_is_skipped()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-lang").FullName;
        var media = Path.Combine(dir, "Anime S01E01.mkv"); File.WriteAllText(media, "not really a video");
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Audio, Index = 1, Channels = 2, IsDefault = true, Language = "jpn" },
        });
        PluginWiringTests.EnsurePlugin(new PluginConfiguration { ReadBurnedInSubtitles = false });
        var gen = new SubtitleGenerator(src.Object, new Mock<IMediaEncoder>().Object, new Mock<IHttpClientFactory>().Object, NullLogger<SubtitleGenerator>.Instance);

        Assert.False(await gen.ProcessAsync(item, null, null, CancellationToken.None));
        Assert.True(gen.Failures.ShouldSkip(media));
        Assert.Contains("jpn", gen.Failures.Snapshot()[media].LastError);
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

[Collection("Plugin.Instance")]
public class EngineOwnSubtitlesTests
{
    /// <summary>A fake engine: records what was uploaded; a text job fails when <paramref name="old"/> (an engine before 0.6).</summary>
    private sealed class FakeEngine(bool old, bool refuseNew = false, string? emptyLang = null, Action? onSubmit = null) : HttpMessageHandler
    {
        public List<string> Uploads { get; } = new();
        public List<string> Targets { get; } = new();
        private string _kind = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var path = r.RequestUri!.AbsolutePath;
            if (r.Method == HttpMethod.Post && path.EndsWith("/v1/jobs"))
            {
                var form = (MultipartFormDataContent)r.Content!;
                var file = form.First(c => c.Headers.ContentDisposition?.Name?.Trim('"') == "file");
                var targets = await form.First(c => c.Headers.ContentDisposition?.Name?.Trim('"') == "targets").ReadAsStringAsync(ct);
                Targets.Add(targets);
                if (refuseNew && targets.Split(',', StringSplitOptions.RemoveEmptyEntries).Any(t => t is not ("sv" or "es")))
                    return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest) { Content = new StringContent("{\"detail\":\"targets must be from ['es', 'sv']\"}") };
                _kind = file.Headers.ContentDisposition!.FileName!.Trim('"').EndsWith(".srt") ? "srt:" + await file.ReadAsStringAsync(ct) : "audio";
                Uploads.Add(_kind);
                onSubmit?.Invoke();
                return Json("{\"id\":\"j1\"}");
            }
            if (r.Method == HttpMethod.Get && path.EndsWith("/v1/jobs/j1"))
                return Json(old && _kind.StartsWith("srt")
                    ? "{\"id\":\"j1\",\"status\":\"failed\",\"stage\":\"prepare\",\"progress\":0,\"error\":\"CalledProcessError: ffmpeg\"}"
                    : "{\"id\":\"j1\",\"status\":\"done\",\"stage\":\"done\",\"progress\":1}");
            if (emptyLang is not null && path.EndsWith("/srt/" + emptyLang)) return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("") };
            if (path.Contains("/srt/")) return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("1\n00:00:01,000 --> 00:00:02,000\nHej " + path[^2..] + "\n") };
            return Json("{\"ok\":true}");
        }
        private static HttpResponseMessage Json(string s) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(s, System.Text.Encoding.UTF8, "application/json") };
    }

    [Fact]
    public async Task A_subtitle_that_comes_back_empty_is_not_written_and_counts_as_a_failure()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-empty").FullName;
        var media = Path.Combine(dir, "Film (2020).mkv"); File.WriteAllText(media, "not really a video");
        var srt = Path.Combine(dir, "Film (2020).en.srt");
        File.WriteAllText(srt, Srt.Write(Enumerable.Range(0, 40).Select(i => new Cue(i * 3.0, i * 3.0 + 2, $"This is line number {i} of the film.")).ToList()));
        var item = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaBrowser.Model.Entities.MediaStream>
        {
            new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Audio, Index = 1, Channels = 2, Language = "eng" },
            new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Subtitle, Index = 2, IsExternal = true, Path = srt, Language = "eng", Codec = "subrip" },
        });
        var fake = new FakeEngine(old: false, emptyLang: "es");
        var http = new Moq.Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(Moq.It.IsAny<string>())).Returns(() => new HttpClient(fake));
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { UseRemoteEngine = true, EngineUrl = "http://engine.test:8765", CheckSubtitleTiming = false,
            GenerateSwedish = true, GenerateSpanish = true };
        PluginWiringTests.EnsurePlugin(cfg);
        var gen = new SubtitleGenerator(src.Object, new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>().Object, http.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SubtitleGenerator>.Instance);

        Assert.True(await gen.ProcessAsync(item, gen.CreateEngine(cfg)!, null, CancellationToken.None));   // Swedish written
        Assert.True(File.Exists(SubtitleNaming.PathFor(media, "sv", cfg.TagGeneratedFiles, null)));
        Assert.False(File.Exists(SubtitleNaming.PathFor(media, "es", cfg.TagGeneratedFiles, null)));
        Assert.Equal("the es subtitles came out with no lines", gen.Failures.Snapshot()[media].LastError);
        Assert.False(gen.Failures.ShouldSkip(media));   // tried again on a later run
    }

    [Fact]
    public async Task Subtitles_made_from_a_video_replaced_meanwhile_are_not_written()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-replaced").FullName;
        var media = Path.Combine(dir, "Film (2020).mkv"); File.WriteAllText(media, "not really a video");
        var srt = Path.Combine(dir, "Film (2020).en.srt");
        File.WriteAllText(srt, Srt.Write(Enumerable.Range(0, 40).Select(i => new Cue(i * 3.0, i * 3.0 + 2, $"This is line number {i} of the film.")).ToList()));
        var item = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaBrowser.Model.Entities.MediaStream>
        {
            new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Audio, Index = 1, Channels = 2, Language = "eng" },
            new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Subtitle, Index = 2, IsExternal = true, Path = srt, Language = "eng", Codec = "subrip" },
        });
        // Sonarr puts a better release in its place while the engine works
        var fake = new FakeEngine(old: false, onSubmit: () => File.WriteAllText(media, "a better release, of another size"));
        var http = new Moq.Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(Moq.It.IsAny<string>())).Returns(() => new HttpClient(fake));
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { UseRemoteEngine = true, EngineUrl = "http://engine.test:8765", CheckSubtitleTiming = false };
        PluginWiringTests.EnsurePlugin(cfg);
        var gen = new SubtitleGenerator(src.Object, new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>().Object, http.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SubtitleGenerator>.Instance);

        var e = await Assert.ThrowsAsync<ItemNotReadyException>(() => gen.ProcessAsync(item, gen.CreateEngine(cfg)!, null, CancellationToken.None));
        Assert.Contains("replaced", e.Message);
        Assert.Empty(Directory.GetFiles(dir, "*.asubz.srt"));
        Assert.False(gen.Failures.Snapshot().ContainsKey(media));   // not a failure: made from the new file later
    }

    [Fact]
    public async Task The_engine_gets_the_videos_english_subtitles_instead_of_its_audio()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-remote-own").FullName;
        var media = Path.Combine(dir, "Film (2020).mkv"); File.WriteAllText(media, "not really a video");
        var srt = Path.Combine(dir, "Film (2020).en.srt");
        File.WriteAllText(srt, Srt.Write(Enumerable.Range(0, 40).Select(i => new Cue(i * 3.0, i * 3.0 + 2, $"This is line number {i} of the film.")).ToList()));
        var item = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaBrowser.Model.Entities.MediaStream>
        {
            new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Audio, Index = 1, Channels = 2, Language = "eng" },
            new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Subtitle, Index = 2, IsExternal = true, Path = srt, Language = "eng", Codec = "subrip" },
        });
        var fake = new FakeEngine(old: false);
        var http = new Moq.Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(Moq.It.IsAny<string>())).Returns(() => new HttpClient(fake));
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { UseRemoteEngine = true, EngineUrl = "http://engine.test:8765", CheckSubtitleTiming = false };
        PluginWiringTests.EnsurePlugin(cfg);
        var gen = new SubtitleGenerator(src.Object, new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>().Object, http.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SubtitleGenerator>.Instance);

        Assert.True(await gen.ProcessAsync(item, gen.CreateEngine(cfg)!, null, CancellationToken.None));
        Assert.Single(fake.Uploads);
        Assert.StartsWith("srt:", fake.Uploads[0]);
        Assert.Contains("line number 39", fake.Uploads[0]);
        Assert.Contains("Hej sv", File.ReadAllText(Path.Combine(dir, "Film (2020).sv.asubz.srt")));
        Assert.Contains("Hej es", File.ReadAllText(Path.Combine(dir, "Film (2020).es.asubz.srt")));
        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "asubz-*.srt").Where(f => File.GetLastWriteTimeUtc(f) > DateTime.UtcNow.AddMinutes(-1)));
    }

    [Fact]
    public async Task An_engine_that_refuses_newer_languages_still_makes_swedish_and_spanish()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-remote-refuse").FullName;
        var media = Path.Combine(dir, "Film (2020).mkv"); File.WriteAllText(media, "not really a video");
        var srt = Path.Combine(dir, "Film (2020).en.srt");
        File.WriteAllText(srt, Srt.Write(Enumerable.Range(0, 40).Select(i => new Cue(i * 3.0, i * 3.0 + 2, $"This is line number {i} of the film.")).ToList()));
        var item = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaBrowser.Model.Entities.MediaStream>
        {
            new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Audio, Index = 1, Channels = 2, Language = "eng" },
            new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Subtitle, Index = 2, IsExternal = true, Path = srt, Language = "eng", Codec = "subrip" },
        });
        var fake = new FakeEngine(old: false, refuseNew: true);
        var http = new Moq.Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(Moq.It.IsAny<string>())).Returns(() => new HttpClient(fake));
        var url = $"http://old-{Guid.NewGuid():N}.test:8765";
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { UseRemoteEngine = true, EngineUrl = url, CheckSubtitleTiming = false, MoreLanguages = new[] { "de" } };
        PluginWiringTests.EnsurePlugin(cfg);
        var gen = new SubtitleGenerator(src.Object, new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>().Object, http.Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SubtitleGenerator>.Instance);

        Assert.True(await gen.ProcessAsync(item, gen.CreateEngine(cfg)!, null, CancellationToken.None));
        Assert.Equal(new[] { "sv,es,de", "sv,es" }, fake.Targets);
        Assert.True(File.Exists(Path.Combine(dir, "Film (2020).sv.asubz.srt")));
        Assert.False(File.Exists(Path.Combine(dir, "Film (2020).de.asubz.srt")));
        Assert.Contains("de", EngineClient.Refused(url));
        Assert.Empty(gen.Missing(item, cfg));                        // German isn't asked of this engine for a while
        Assert.False(await gen.ProcessAsync(item, gen.CreateEngine(cfg)!, null, CancellationToken.None));
        Assert.Equal(2, fake.Targets.Count);                         // no new job only for German
        EngineClient.Remember(url, new[] { "de" }, DateTime.UtcNow.AddSeconds(-1));
        Assert.Equal(new[] { "de" }, gen.Missing(item, cfg));        // asked again later (the engine may be updated)
    }

    [EnvFact("ASUBZ_TEST_MEDIA")]
    public async Task An_engine_that_cannot_translate_text_gets_the_audio()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-remote-old").FullName;
        var media = Path.Combine(dir, "Film (2020).mkv"); File.Copy(Environment.GetEnvironmentVariable("ASUBZ_TEST_MEDIA")!, media);
        var srt = Path.Combine(dir, "Film (2020).en.srt");
        File.WriteAllText(srt, Srt.Write(Enumerable.Range(0, 40).Select(i => new Cue(i * 3.0, i * 3.0 + 2, $"This is line number {i} of the film.")).ToList()));
        var item = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaBrowser.Model.Entities.MediaStream>
        {
            new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Audio, Index = 1, Channels = 1, Language = "eng" },
            new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Subtitle, Index = 2, IsExternal = true, Path = srt, Language = "eng", Codec = "subrip" },
        });
        var fake = new FakeEngine(old: true);
        var http = new Moq.Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(Moq.It.IsAny<string>())).Returns(() => new HttpClient(fake));
        var enc = new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns("ffmpeg");
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { UseRemoteEngine = true, EngineUrl = "http://engine.test:8765", CheckSubtitleTiming = false };
        PluginWiringTests.EnsurePlugin(cfg);
        var gen = new SubtitleGenerator(src.Object, enc.Object, http.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<SubtitleGenerator>.Instance);

        Assert.True(await gen.ProcessAsync(item, gen.CreateEngine(cfg)!, null, CancellationToken.None));
        Assert.Equal(2, fake.Uploads.Count);
        Assert.StartsWith("srt:", fake.Uploads[0]);
        Assert.Equal("audio", fake.Uploads[1]);
        Assert.True(File.Exists(Path.Combine(dir, "Film (2020).sv.asubz.srt")));
    }
}
