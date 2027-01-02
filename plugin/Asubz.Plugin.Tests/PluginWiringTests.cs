using Asubz.Plugin.Local;
using Asubz.Plugin;
using Asubz.Plugin.Configuration;
using Asubz.Plugin.Services;
using Asubz.Plugin.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

/// <summary>Everything except Jellyfin itself: DI wiring as Jellyfin does it, and one full item run through real
/// ffmpeg + the real engine (only when ASUBZ_ENGINE_URL and ASUBZ_TEST_MEDIA are set).</summary>
[Collection("Plugin.Instance")]   // Plugin.Instance is global: tests that set it must not run in parallel
public class PluginWiringTests
{
    internal static readonly object PluginInitLock = new();

    internal static Plugin EnsurePlugin(PluginConfiguration cfg)
    {
        lock (PluginInitLock)
        {
            var dir = Directory.CreateTempSubdirectory("asubz-plugin").FullName;
            var paths = new Mock<IApplicationPaths>();
            paths.SetupGet(p => p.PluginConfigurationsPath).Returns(dir);
            paths.SetupGet(p => p.PluginsPath).Returns(dir);
            paths.SetupGet(p => p.DataPath).Returns(dir);
            var xml = new Mock<IXmlSerializer>();
            xml.Setup(x => x.DeserializeFromFile(It.IsAny<Type>(), It.IsAny<string>())).Returns(cfg);
            var p = new Plugin(paths.Object, xml.Object);
            p.UpdateConfiguration(cfg);
            return p;
        }
    }

    private static ServiceProvider Services(Mock<ILibraryManager> lib, Mock<IMediaSourceManager> src, string ffmpeg, ILoggerProvider? log = null)
    {
        var enc = new Mock<IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns(ffmpeg);
        var sc = new ServiceCollection();
        sc.AddLogging(b => b.AddProvider(log ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerProvider.Instance));
        sc.AddHttpClient();
        sc.AddSingleton(lib.Object); sc.AddSingleton(src.Object); sc.AddSingleton(enc.Object);
        sc.AddSingleton(new Mock<MediaBrowser.Controller.Providers.IProviderManager>().Object);   // provided by Jellyfin
        sc.AddSingleton(new Mock<MediaBrowser.Model.IO.IFileSystem>().Object);
        sc.AddSingleton(new Mock<MediaBrowser.Controller.Session.ISessionManager>().Object);
        new PluginServiceRegistrator().RegisterServices(sc, new Mock<IServerApplicationHost>().Object);
        return sc.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    [Fact]
    public void Registered_services_and_the_scheduled_task_resolve_like_in_jellyfin()
    {
        EnsurePlugin(new PluginConfiguration());
        using var sp = Services(new Mock<ILibraryManager>(), new Mock<IMediaSourceManager>(), "ffmpeg");
        Assert.NotNull(sp.GetRequiredService<SubtitleGenerator>());
        Assert.Contains(sp.GetServices<IHostedService>(), h => h is AutoProcessor);
        // Jellyfin creates IScheduledTask implementations with ActivatorUtilities from the same provider
        var task = ActivatorUtilities.CreateInstance<GenerateSubtitlesTask>(sp);
        Assert.Equal("AsubzGenerateSubtitles", task.Key);
        // one AutoProcessor: the hosted service and the one the API's "Generate now" uses
        Assert.Same(sp.GetRequiredService<AutoProcessor>(), sp.GetServices<IHostedService>().OfType<AutoProcessor>().Single());
        Assert.NotNull(ActivatorUtilities.CreateInstance<Asubz.Plugin.Api.AsubzController>(sp));
    }

    [EnvFact("ASUBZ_ENGINE_URL", "ASUBZ_TEST_MEDIA")]
    public async Task Full_item_run_writes_three_subtitle_files()
    {
        var url = Environment.GetEnvironmentVariable("ASUBZ_ENGINE_URL");
        var sample = Environment.GetEnvironmentVariable("ASUBZ_TEST_MEDIA");
        if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(sample)) return;

        var dir = Directory.CreateTempSubdirectory("asubz-lib").FullName;
        var media = Path.Combine(dir, "Sample Film (2026).mkv");
        File.Copy(sample, media);
        var item = new Movie { Id = Guid.NewGuid(), Path = media };

        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Index = 0 },
            new() { Type = MediaStreamType.Audio, Index = 1, Channels = 1, IsDefault = true, Language = "eng" },
            new() { Type = MediaStreamType.Audio, Index = 2, Channels = 1, Title = "Director Commentary" },
            new() { Type = MediaStreamType.Subtitle, Index = 3, Language = "eng", IsForced = true },   // must not count
        });
        var cfg = new PluginConfiguration { UseRemoteEngine = true, EngineUrl = url };
        EnsurePlugin(cfg);
        using var sp = Services(new Mock<ILibraryManager>(), src, "ffmpeg");
        var gen = sp.GetRequiredService<SubtitleGenerator>();

        var reported = new List<double>();
        var ok = await gen.ProcessAsync(item, gen.CreateEngine(cfg)!, new SyncProgress(reported.Add), CancellationToken.None);

        Assert.True(ok);
        foreach (var l in new[] { "en", "sv", "es" })
        {
            var f = Path.Combine(dir, $"Sample Film (2026).{l}.asubz.srt");
            Assert.True(File.Exists(f), f);
            Assert.Contains("-->", File.ReadAllText(f));
        }
        Assert.Contains("weather", File.ReadAllText(Path.Combine(dir, "Sample Film (2026).en.asubz.srt")), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        Assert.Equal(100, reported[^1]);
        // second run: nothing left to do, nothing overwritten
        Assert.False(await gen.ProcessAsync(item, gen.CreateEngine(cfg)!, null, CancellationToken.None));
    }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> All = new();
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            All.Enqueue(formatter(state, exception));
    }

    /// <summary>Run 357: a video's shot changes are looked for while its speech is transcribed, and the cues are timed to
    /// them (ASUBZ_SHOTS_MEDIA: a 1080p video with English speech).</summary>
    [EnvFact("ASUBZ_COHERE_OFFICIAL_DIR", "ASUBZ_SHOTS_MEDIA")]
    public async Task Shot_changes_found_alongside_the_speech_time_the_cues()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-shots").FullName;
        var media = Path.Combine(dir, "Sample Film (2026).mkv");
        File.Copy(Environment.GetEnvironmentVariable("ASUBZ_SHOTS_MEDIA")!, media);
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Index = 0, Width = 1920, Height = 1080, Codec = "hevc" },
            new() { Type = MediaStreamType.Audio, Index = 1, Channels = 6, IsDefault = true, Language = "eng" },
        });
        var cfg = new PluginConfiguration { GenerateSwedish = false, GenerateSpanish = false, SpeakerDashes = false, SpeechModel = "cohere", ReadBurnedInSubtitles = false };
        Assert.True(cfg.TimeToShotChanges);
        EnsurePlugin(cfg);
        var log = new Lines();
        using var sp = Services(new Mock<ILibraryManager>(), src, "ffmpeg", log);
        var gen = sp.GetRequiredService<SubtitleGenerator>();
        var cohere = gen.Models.DirOf(CohereModel.Files);
        Directory.CreateDirectory(cohere);
        foreach (var f in Directory.GetFiles(Environment.GetEnvironmentVariable("ASUBZ_COHERE_OFFICIAL_DIR")!))
            File.Copy(f, Path.Combine(cohere, Path.GetFileName(f)), overwrite: true);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(await gen.ProcessAsync(item, null, null, CancellationToken.None));
        Console.WriteLine($"whole job {sw.Elapsed.TotalSeconds:F0} s");
        foreach (var l in log.All.Where(l => l.Contains("shot changes") || l.Contains("sung") || l.Contains("sound model") || l.Contains("lyrics") || l.Contains("words"))) Console.WriteLine(l);
        Assert.Contains(log.All, l => l.Contains(" shot changes in ") && l.Contains("cues timed to them"));
        Assert.True(new FileInfo(Path.Combine(dir, "Sample Film (2026).en.asubz.srt")).Length > 1000);
    }

    /// <summary>Run 365: sung lines are left out of a film, and a musical keeps them (ASUBZ_SONG_MEDIA: the opening song of
    /// a film, 1:07-1:21, whose last line is sung as clearly as speech and so stays; ASUBZ_CED_DIR: CED tiny's model).</summary>
    [EnvFact("ASUBZ_COHERE_OFFICIAL_DIR", "ASUBZ_SONG_MEDIA", "ASUBZ_CED_DIR")]
    public async Task Sung_lines_are_left_out_of_a_film_and_a_musical_keeps_them()
    {
        foreach (var musical in new[] { false, true })
        {
            var dir = Directory.CreateTempSubdirectory("asubz-song").FullName;
            var media = Path.Combine(dir, "Sample Film (2026).mkv");
            File.Copy(Environment.GetEnvironmentVariable("ASUBZ_SONG_MEDIA")!, media);
            var item = new Movie { Id = Guid.NewGuid(), Path = media, Genres = musical ? new[] { "Musical" } : new[] { "Action" } };
            var src = new Mock<IMediaSourceManager>();
            src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
            {
                new() { Type = MediaStreamType.Audio, Index = 0, Channels = 2, IsDefault = true, Language = "eng" },
            });
            var cfg = new PluginConfiguration { GenerateSwedish = false, GenerateSpanish = false, SpeakerDashes = false, SpeechModel = "cohere", ReadBurnedInSubtitles = false };
            Assert.True(cfg.LeaveOutLyrics);
            EnsurePlugin(cfg);
            var log = new Lines();
            using var sp = Services(new Mock<ILibraryManager>(), src, "ffmpeg", log);
            var gen = sp.GetRequiredService<SubtitleGenerator>();
            var cohere = gen.Models.DirOf(CohereModel.Files);
            Directory.CreateDirectory(cohere);
            foreach (var f in Directory.GetFiles(Environment.GetEnvironmentVariable("ASUBZ_COHERE_OFFICIAL_DIR")!))
                File.Copy(f, Path.Combine(cohere, Path.GetFileName(f)), overwrite: true);
            var songs = gen.Models.DirOf(ModelStore.Songs);
            Directory.CreateDirectory(songs);
            var ced = Environment.GetEnvironmentVariable("ASUBZ_CED_DIR")!;
            File.Copy(Path.Combine(ced, File.Exists(Path.Combine(ced, "model.int8.onnx")) ? "model.int8.onnx" : "tiny.model.int8.onnx"), Path.Combine(songs, ModelStore.Songs.Files[0].Name), overwrite: true);
            var made = await gen.ProcessAsync(item, null, null, CancellationToken.None);
            foreach (var l in log.All.Where(l => l.Contains("sung") || l.Contains("skipped"))) Console.WriteLine(l);
            var srtPath = Path.Combine(dir, "Sample Film (2026).en.asubz.srt");
            if (File.Exists(srtPath)) Console.WriteLine(File.ReadAllText(srtPath));
            Assert.True(made, gen.Failures.Snapshot().TryGetValue(media, out var why) ? why.LastError : "no failure recorded");
            var text = File.ReadAllText(srtPath);
            Assert.Equal(!musical, !text.Contains("Don't they know", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(!musical, log.All.Any(l => l.Contains("sung words left out")));
            Assert.Contains("anymore", text);   // heard as clearly as speech: not a candidate, kept
        }
    }

    /// <summary>Run 137: the default "automatic" speech model on a machine with 8 GB or more is Cohere Transcribe 2 Nano,
    /// end to end (ASUBZ_COHERE_OFFICIAL_DIR: the official files, with the rebuilt weights to skip the rebuild).</summary>
    [EnvFact("ASUBZ_COHERE_OFFICIAL_DIR", "ASUBZ_TEST_MEDIA")]
    public async Task Automatic_speech_model_uses_cohere_on_a_big_server()
    {
        if (!SubtitleGenerator.AutoPicksCohere(SubtitleGenerator.TotalMemoryBytes())) return;   // a small machine: Parakeet
        var dir = Directory.CreateTempSubdirectory("asubz-auto").FullName;
        var media = Path.Combine(dir, "Sample Film (2026).mkv");
        File.Copy(Environment.GetEnvironmentVariable("ASUBZ_TEST_MEDIA")!, media);
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Audio, Index = 1, Channels = 1, IsDefault = true, Language = "eng" },
        });
        var cfg = new PluginConfiguration { GenerateSwedish = false, GenerateSpanish = false, SpeakerDashes = false };
        Assert.Equal("auto", cfg.SpeechModel);
        EnsurePlugin(cfg);
        using var sp = Services(new Mock<ILibraryManager>(), src, "ffmpeg");
        var gen = sp.GetRequiredService<SubtitleGenerator>();
        var cohere = gen.Models.DirOf(CohereModel.Files);
        Directory.CreateDirectory(cohere);
        foreach (var f in Directory.GetFiles(Environment.GetEnvironmentVariable("ASUBZ_COHERE_OFFICIAL_DIR")!))
            File.Copy(f, Path.Combine(cohere, Path.GetFileName(f)), overwrite: true);
        Assert.True(gen.Models.IsReady(CohereModel.Files));
        Assert.True(await gen.ProcessAsync(item, null, null, CancellationToken.None));
        Assert.Contains("weather", File.ReadAllText(Path.Combine(dir, "Sample Film (2026).en.asubz.srt")), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("cohere", gen.Quality.Snapshot().Single(q => q.Key == media).Value.Model);
    }

    /// <summary>Built-in engine end to end: real ffmpeg, real Parakeet on the CPU. The model files are copied from
    /// ASUBZ_PARAKEET_DIR into the plugin's model folder so nothing is downloaded.</summary>
    [EnvFact("ASUBZ_PARAKEET_DIR", "ASUBZ_TEST_MEDIA", "ASUBZ_OPUS_SV", "ASUBZ_OPUS_ES")]
    public async Task Full_item_run_with_the_built_in_engine_writes_all_three_languages()
    {
        var models = Environment.GetEnvironmentVariable("ASUBZ_PARAKEET_DIR");
        var sample = Environment.GetEnvironmentVariable("ASUBZ_TEST_MEDIA");
        var sv = Environment.GetEnvironmentVariable("ASUBZ_OPUS_SV");   // Hugging Face snapshots of Xenova/opus-mt-en-sv / -es
        var es = Environment.GetEnvironmentVariable("ASUBZ_OPUS_ES");
        if (string.IsNullOrEmpty(models) || string.IsNullOrEmpty(sample) || string.IsNullOrEmpty(sv) || string.IsNullOrEmpty(es)) return;

        var dir = Directory.CreateTempSubdirectory("asubz-lib").FullName;
        var media = Path.Combine(dir, "Sample Film (2026).mkv");
        File.Copy(sample, media);
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Index = 0 },
            new() { Type = MediaStreamType.Audio, Index = 1, Channels = 1, IsDefault = true, Language = "eng" },
            new() { Type = MediaStreamType.Audio, Index = 9, Channels = 6, IsExternal = true, Path = "/elsewhere/x.ac3" },   // must be ignored
        });
        var cfg = new PluginConfiguration { SpeechModel = "parakeet" };   // built-in engine with the model copied below
        EnsurePlugin(cfg);
        using var sp = Services(new Mock<ILibraryManager>(), src, "ffmpeg");
        var gen = sp.GetRequiredService<SubtitleGenerator>();
        Assert.Null(gen.CreateEngine(cfg));
        Assert.Equal(new[] { "en", "sv", "es" }, SubtitleGenerator.WantedLanguages(cfg));
        foreach (var (set, from) in new[] { (ModelStore.Parakeet, models), (ModelStore.OpusEnSv, sv), (ModelStore.OpusEnEs, es) })
        {
            Directory.CreateDirectory(gen.Models.DirOf(set));
            foreach (var f in set.Files)
                File.Copy(Path.Combine(from, f.Remote ?? f.Name), Path.Combine(gen.Models.DirOf(set), f.Name), overwrite: true);
            Assert.True(gen.Models.IsReady(set));
        }

        var reported = new List<double>();
        Assert.True(await gen.ProcessAsync(item, null, new SyncProgress(reported.Add), CancellationToken.None));
        var en = Path.Combine(dir, "Sample Film (2026).en.asubz.srt");
        Assert.Contains("weather", File.ReadAllText(en), StringComparison.OrdinalIgnoreCase);
        var enCues = File.ReadAllText(en).Split("\n\n").Length;
        foreach (var (lang, word) in new[] { ("sv", "vädret"), ("es", "tiempo") })
        {
            var text = File.ReadAllText(Path.Combine(dir, $"Sample Film (2026).{lang}.asubz.srt"));
            Assert.Contains(word, text, StringComparison.OrdinalIgnoreCase);
            Assert.InRange(text.Split("\n\n").Length, enCues / 2, enCues);   // same timing, a few cues may merge
            File.Copy(Path.Combine(dir, $"Sample Film (2026).{lang}.asubz.srt"), Path.Combine(Path.GetTempPath(), $"asubz-e2e.{lang}.srt"), true);
        }
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        Assert.Equal(100, reported[^1]);
        Assert.False(await gen.ProcessAsync(item, null, null, CancellationToken.None));
    }

    /// <summary>A film whose speech isn't English but which has English subtitles: translated from them, with no speech
    /// model (run 113: 550 such videos on the test server were skipped as "not English").</summary>
    [EnvFact("ASUBZ_TEST_MEDIA", "ASUBZ_OPUS_SV", "ASUBZ_OPUS_ES")]
    public async Task Foreign_film_with_english_subtitles_is_translated_from_them()
    {
        var sample = Environment.GetEnvironmentVariable("ASUBZ_TEST_MEDIA")!;
        var dir = Directory.CreateTempSubdirectory("asubz-foreign").FullName;
        var media = Path.Combine(dir, "Foreign Film (2026).mkv");
        File.Copy(sample, media);
        var srt = Path.Combine(dir, "Foreign Film (2026).en.srt");
        // 40 lines: fewer are taken for a forced or partial track
        var lines = new[] { "Tonight we are going to talk about the weather.", "It has been raining for three days.", "Nobody in town seems to mind.", "Where are you going?" };
        File.WriteAllText(srt, Asubz.Plugin.Local.Srt.Write(Enumerable.Range(0, 40).Select(i => new Asubz.Plugin.Local.Cue(i * 3.0, i * 3.0 + 2.5, lines[i % lines.Length])).ToList()));
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Index = 0 },
            new() { Type = MediaStreamType.Audio, Index = 1, Channels = 1, IsDefault = true, Language = "kor" },
            new() { Type = MediaStreamType.Subtitle, Index = 2, IsExternal = true, Path = srt, Language = "eng", Codec = "subrip" },
        });
        var cfg = new PluginConfiguration();
        EnsurePlugin(cfg);
        using var sp = Services(new Mock<ILibraryManager>(), src, "ffmpeg");
        var gen = sp.GetRequiredService<SubtitleGenerator>();
        foreach (var (set, from) in new[] { (ModelStore.OpusEnSv, Environment.GetEnvironmentVariable("ASUBZ_OPUS_SV")!), (ModelStore.OpusEnEs, Environment.GetEnvironmentVariable("ASUBZ_OPUS_ES")!) })
        {
            Directory.CreateDirectory(gen.Models.DirOf(set));
            foreach (var f in set.Files)
                File.Copy(Path.Combine(from, f.Remote ?? f.Name), Path.Combine(gen.Models.DirOf(set), f.Name), overwrite: true);
        }
        var made = await gen.ProcessAsync(item, null, null, CancellationToken.None);
        Assert.True(made, gen.Failures.Snapshot().TryGetValue(media, out var why) ? why.LastError : "no failure recorded");
        Assert.Contains("vädret", File.ReadAllText(Path.Combine(dir, "Foreign Film (2026).sv.asubz.srt")), StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(dir, "Foreign Film (2026).es.asubz.srt")));
        Assert.False(File.Exists(Path.Combine(dir, "Foreign Film (2026).en.asubz.srt")));
        Assert.False(gen.Failures.ShouldSkip(media));
        Assert.Equal("subtitles", gen.Quality.Snapshot()[media].Source);
    }

    /// <summary>A film whose speech isn't English, with English subtitles burned into the picture: read with the real text
    /// reader and translated (ASUBZ_HARDSUB_CLIP: 5 minutes, Korean audio, 54 English lines burned in).</summary>
    [EnvFact("ASUBZ_HARDSUB_CLIP", "ASUBZ_OCR_DIR", "ASUBZ_OPUS_SV", "ASUBZ_OPUS_ES")]
    public async Task Foreign_film_with_english_burned_in_is_read_and_translated()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-hardsub").FullName;
        var media = Path.Combine(dir, "Burned Film (2026).mkv");
        File.Copy(Environment.GetEnvironmentVariable("ASUBZ_HARDSUB_CLIP")!, media);
        var item = new Movie { Id = Guid.NewGuid(), Path = media, RunTimeTicks = TimeSpan.FromSeconds(300).Ticks };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Video, Index = 0, Width = 1920, Height = 1080 },
            new() { Type = MediaStreamType.Audio, Index = 1, Channels = 6, IsDefault = true, Language = "kor" },
        });
        var cfg = new PluginConfiguration();
        EnsurePlugin(cfg);
        using var sp = Services(new Mock<ILibraryManager>(), src, "ffmpeg");
        var gen = sp.GetRequiredService<SubtitleGenerator>();
        foreach (var (set, from, remote) in new[] { (ModelStore.OpusEnSv, Environment.GetEnvironmentVariable("ASUBZ_OPUS_SV")!, true),
                     (ModelStore.OpusEnEs, Environment.GetEnvironmentVariable("ASUBZ_OPUS_ES")!, true), (ModelStore.ScreenText, Environment.GetEnvironmentVariable("ASUBZ_OCR_DIR")!, false) })
        {
            Directory.CreateDirectory(gen.Models.DirOf(set));
            foreach (var f in set.Files)
                File.Copy(Path.Combine(from, remote ? f.Remote ?? f.Name : f.Name), Path.Combine(gen.Models.DirOf(set), f.Name), overwrite: true);
            Assert.True(gen.Models.IsReady(set));
        }
        var made = await gen.ProcessAsync(item, null, null, CancellationToken.None);
        Assert.True(made, gen.Failures.Snapshot().TryGetValue(media, out var why) ? why.LastError : "no failure recorded");
        var en = Asubz.Plugin.Local.Srt.Read(File.ReadAllText(Path.Combine(dir, "Burned Film (2026).en.asubz.srt")));
        Assert.InRange(en.Count, 45, 60);
        Assert.Contains(en, c => c.Text.Contains("sandwalk", StringComparison.OrdinalIgnoreCase));
        Assert.True(File.Exists(Path.Combine(dir, "Burned Film (2026).sv.asubz.srt")));
        Assert.True(File.Exists(Path.Combine(dir, "Burned Film (2026).es.asubz.srt")));
        Assert.Equal("burned-in", gen.Quality.Snapshot()[media].Source);
    }

    private sealed class SyncProgress(Action<double> f) : IProgress<double> { public void Report(double v) => f(v); }
}

[Collection("Plugin.Instance")]
public class EngineOutageTests
{
    [EnvFact("ASUBZ_TEST_MEDIA")]
    public async Task Unreachable_engine_is_not_recorded_as_a_media_failure()
    {
        var sample = Environment.GetEnvironmentVariable("ASUBZ_TEST_MEDIA");
        if (string.IsNullOrEmpty(sample)) return;   // needs ffmpeg + a real file for the extraction step
        var dir = Directory.CreateTempSubdirectory("asubz-out").FullName;
        var media = Path.Combine(dir, "Film.mkv"); File.Copy(sample, media);
        var item = new MediaBrowser.Controller.Entities.Movies.Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Moq.Mock<MediaBrowser.Controller.Library.IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaBrowser.Model.Entities.MediaStream>
            { new() { Type = MediaBrowser.Model.Entities.MediaStreamType.Audio, Index = 1, Channels = 1 } });
        var enc = new Moq.Mock<MediaBrowser.Controller.MediaEncoding.IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns("ffmpeg");
        var http = new Moq.Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(Moq.It.IsAny<string>())).Returns(() => new HttpClient());
        var cfg = new Asubz.Plugin.Configuration.PluginConfiguration { UseRemoteEngine = true, EngineUrl = "http://127.0.0.1:9" };   // nothing listens on port 9
        PluginWiringTests.EnsurePlugin(cfg);
        var gen = new SubtitleGenerator(src.Object, enc.Object, http.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<SubtitleGenerator>.Instance);

        for (var i = 0; i < FailureStore.MaxAttempts + 1; i++)
            await Assert.ThrowsAsync<EngineUnavailableException>(() => gen.ProcessAsync(item, gen.CreateEngine(cfg)!, null, CancellationToken.None));
        Assert.False(gen.Failures.ShouldSkip(media));
        Assert.Empty(Directory.GetFiles(dir, "*.srt"));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }
}

[Collection("Plugin.Instance")]   // Plugin.Instance is global: tests that set it must not run in parallel
public class OtherLanguageEndToEndTests
{
    /// <summary>Run 119: Swedish speech, no English subtitles: transcribed in Swedish (the Swedish subtitle is the
    /// transcript itself), translated to English, and Spanish from the English.</summary>
    [EnvFact("ASUBZ_SV_CLIP", "ASUBZ_V3_DIR", "ASUBZ_MT_TO_EN", "ASUBZ_OPUS_ES")]
    public async Task Swedish_speech_gets_all_three_subtitles()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-sv").FullName;
        var media = Path.Combine(dir, "Svensk Serie S01E01.mkv");
        File.Copy(Environment.GetEnvironmentVariable("ASUBZ_SV_CLIP")!, media);
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Audio, Index = 0, Channels = 1, IsDefault = true, Language = "swe" },
        });
        var cfg = new PluginConfiguration { ReadBurnedInSubtitles = false, SpeakerDashes = false };
        PluginWiringTests.EnsurePlugin(cfg);
        var enc = new Mock<IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns("ffmpeg");
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        var gen = new SubtitleGenerator(src.Object, enc.Object, http.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<SubtitleGenerator>.Instance);
        foreach (var (set, from) in new[] { (ModelStore.ParakeetV3, "ASUBZ_V3_DIR"), (ModelStore.OpusSvEn, "ASUBZ_MT_TO_EN"), (ModelStore.OpusEnEs, "ASUBZ_OPUS_ES") })
        {
            Directory.CreateDirectory(gen.Models.DirOf(set));
            foreach (var f in set.Files)
                File.Copy(Path.Combine(Environment.GetEnvironmentVariable(from)!, f.Remote ?? f.Name), Path.Combine(gen.Models.DirOf(set), f.Name), overwrite: true);
            Assert.True(gen.Models.IsReady(set));
        }
        Assert.True(await gen.ProcessAsync(item, null, null, CancellationToken.None));
        string Read(string l) => File.ReadAllText(Path.Combine(dir, $"Svensk Serie S01E01.{l}.asubz.srt"));
        Assert.Contains("perfekt", Read("sv"));
        Assert.Contains("perfect", Read("en"));
        Assert.Contains("perfect", Read("es"));   // "perfecto"
        Assert.InRange(Srt.Read(Read("en")).Count, Srt.Read(Read("sv")).Count / 2, Srt.Read(Read("sv")).Count + 5);
    }
    /// <summary>Run 131: a damaged voice model costs the dashes only, and is removed so it is fetched again.</summary>
    [EnvFact("ASUBZ_SV_CLIP", "ASUBZ_V3_DIR", "ASUBZ_MT_TO_EN", "ASUBZ_SPK_DIR")]
    public async Task A_damaged_voice_model_is_removed_and_the_subtitles_still_made()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-spk").FullName;
        var media = Path.Combine(dir, "Svensk Serie S01E02.mkv");
        File.Copy(Environment.GetEnvironmentVariable("ASUBZ_SV_CLIP")!, media);
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Audio, Index = 0, Channels = 1, IsDefault = true, Language = "swe" },
        });
        var cfg = new PluginConfiguration { ReadBurnedInSubtitles = false, SpeakerDashes = true, GenerateSpanish = false };
        PluginWiringTests.EnsurePlugin(cfg);
        var enc = new Mock<IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns("ffmpeg");
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        var gen = new SubtitleGenerator(src.Object, enc.Object, http.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<SubtitleGenerator>.Instance);
        foreach (var (set, from) in new[] { (ModelStore.ParakeetV3, "ASUBZ_V3_DIR"), (ModelStore.OpusSvEn, "ASUBZ_MT_TO_EN"), (ModelStore.Speaker, "ASUBZ_SPK_DIR") })
        {
            Directory.CreateDirectory(gen.Models.DirOf(set));
            foreach (var f in set.Files)
                File.Copy(Path.Combine(Environment.GetEnvironmentVariable(from)!, f.Remote ?? f.Name), Path.Combine(gen.Models.DirOf(set), f.Name), overwrite: true);
        }
        var voice = Path.Combine(gen.Models.DirOf(ModelStore.Speaker), ModelStore.Speaker.Files[0].Name);
        using (var fs = File.OpenWrite(voice)) fs.Write(new byte[4096]);   // header gone, size unchanged
        Assert.True(await gen.ProcessAsync(item, null, null, CancellationToken.None));
        Assert.Contains("perfekt", File.ReadAllText(Path.Combine(dir, "Svensk Serie S01E02.sv.asubz.srt")));
        Assert.False(File.Exists(voice));
    }

    /// <summary>Run 125: audio tagged Swedish whose speech is English is treated as English: the English subtitle is
    /// the transcript and the Swedish one a translation of it (not the English transcript under a Swedish name).</summary>
    [EnvFact("ASUBZ_EN_CLIP", "ASUBZ_V3_DIR", "ASUBZ_MT_TO_EN", "ASUBZ_OPUS_SV")]
    public async Task English_speech_tagged_swedish_is_treated_as_english()
    {
        var dir = Directory.CreateTempSubdirectory("asubz-mistag").FullName;
        var media = Path.Combine(dir, "Film (2020).mkv");
        File.Copy(Environment.GetEnvironmentVariable("ASUBZ_EN_CLIP")!, media);
        var item = new Movie { Id = Guid.NewGuid(), Path = media };
        var src = new Mock<IMediaSourceManager>();
        src.Setup(s => s.GetMediaStreams(item.Id)).Returns(new List<MediaStream>
        {
            new() { Type = MediaStreamType.Audio, Index = 0, Channels = 1, IsDefault = true, Language = "swe" },
        });
        var cfg = new PluginConfiguration { ReadBurnedInSubtitles = false, SpeakerDashes = false, GenerateSpanish = false };
        PluginWiringTests.EnsurePlugin(cfg);
        var enc = new Mock<IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns("ffmpeg");
        var http = new Mock<IHttpClientFactory>(); http.Setup(h => h.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        var gen = new SubtitleGenerator(src.Object, enc.Object, http.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<SubtitleGenerator>.Instance);
        foreach (var (set, from) in new[] { (ModelStore.ParakeetV3, "ASUBZ_V3_DIR"), (ModelStore.OpusSvEn, "ASUBZ_MT_TO_EN"), (ModelStore.OpusEnSv, "ASUBZ_OPUS_SV") })
        {
            Directory.CreateDirectory(gen.Models.DirOf(set));
            foreach (var f in set.Files)
                File.Copy(Path.Combine(Environment.GetEnvironmentVariable(from)!, f.Remote ?? f.Name), Path.Combine(gen.Models.DirOf(set), f.Name), overwrite: true);
        }
        Assert.True(await gen.ProcessAsync(item, null, null, CancellationToken.None));
        string Read(string l) => File.ReadAllText(Path.Combine(dir, $"Film (2020).{l}.asubz.srt"));
        Assert.Contains(" the ", Read("en"));
        Assert.DoesNotContain(" the ", Read("sv"));
        Assert.Contains(" och ", Read("sv") + " ");
    }
}

/// <summary>Run 139: the speech-model migration (run 138) against Jellyfin's real BasePlugin, with an XML serializer that
/// works like Jellyfin's (System.Xml.Serialization; a missing file fails to load).</summary>
[Collection("Plugin.Instance")]   // a new Plugin replaces Plugin.Instance: it ran beside the controller tests, which
                                  // then saw the built-in engine (CI failure after run 177)
public class SettingsMigrationTests
{
    private sealed class RealXml : IXmlSerializer
    {
        public object? DeserializeFromStream(Type type, Stream stream) => new System.Xml.Serialization.XmlSerializer(type).Deserialize(stream);
        public void SerializeToStream(object obj, Stream stream) => new System.Xml.Serialization.XmlSerializer(obj.GetType()).Serialize(stream, obj);
        public void SerializeToFile(object obj, string file) { using var fs = File.Create(file); SerializeToStream(obj, fs); }
        public object? DeserializeFromFile(Type type, string file) { using var fs = File.OpenRead(file); return DeserializeFromStream(type, fs); }
        public object? DeserializeFromBytes(Type type, byte[] buffer) { using var ms = new MemoryStream(buffer); return DeserializeFromStream(type, ms); }
    }

    private static (Plugin P, string File) Start(string? existing)
    {
        var dir = Directory.CreateTempSubdirectory("asubz-settings").FullName;
        var paths = new Mock<IApplicationPaths>();
        paths.SetupGet(p => p.PluginConfigurationsPath).Returns(dir);
        paths.SetupGet(p => p.PluginsPath).Returns(dir);
        paths.SetupGet(p => p.DataPath).Returns(dir);
        var file = Path.Combine(dir, "Asubz.Plugin.xml");
        if (existing is not null) File.WriteAllText(file, existing);
        lock (PluginWiringTests.PluginInitLock) return (new Plugin(paths.Object, new RealXml()), file);
    }

    [Fact]
    public void A_fresh_install_gets_automatic()
    {
        var (p, file) = Start(null);
        Assert.Equal("auto", p.Configuration.SpeechModel);
        if (File.Exists(file)) Assert.Contains("<SpeechModel>auto</SpeechModel>", File.ReadAllText(file));
    }

    [Fact]
    public void Settings_from_an_older_version_keep_parakeet()
    {
        var (p, file) = Start("<?xml version=\"1.0\"?>\n<PluginConfiguration xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">\n  <UseRemoteEngine>false</UseRemoteEngine>\n  <CpuThreads>4</CpuThreads>\n</PluginConfiguration>");
        Assert.Equal("parakeet", p.Configuration.SpeechModel);
        Assert.Equal(4, p.Configuration.CpuThreads);
        Assert.Contains("<SpeechModel>parakeet</SpeechModel>", File.ReadAllText(file));
    }

    [Fact]
    public void A_chosen_speech_model_is_kept()
    {
        var (p, _) = Start("<?xml version=\"1.0\"?>\n<PluginConfiguration>\n  <SpeechModel>auto</SpeechModel>\n</PluginConfiguration>");
        Assert.Equal("auto", p.Configuration.SpeechModel);
    }
}
