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
    private static readonly object PluginInitLock = new();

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

    private static ServiceProvider Services(Mock<ILibraryManager> lib, Mock<IMediaSourceManager> src, string ffmpeg)
    {
        var enc = new Mock<IMediaEncoder>(); enc.SetupGet(e => e.EncoderPath).Returns(ffmpeg);
        var sc = new ServiceCollection();
        sc.AddLogging(b => b.AddProvider(Microsoft.Extensions.Logging.Abstractions.NullLoggerProvider.Instance));
        sc.AddHttpClient();
        sc.AddSingleton(lib.Object); sc.AddSingleton(src.Object); sc.AddSingleton(enc.Object);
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
    }

    [Fact]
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

    /// <summary>Built-in engine end to end: real ffmpeg, real Parakeet on the CPU. The model files are copied from
    /// ASUBZ_PARAKEET_DIR into the plugin's model folder so nothing is downloaded.</summary>
    [Fact]
    public async Task Full_item_run_with_the_built_in_engine_writes_english()
    {
        var models = Environment.GetEnvironmentVariable("ASUBZ_PARAKEET_DIR");
        var sample = Environment.GetEnvironmentVariable("ASUBZ_TEST_MEDIA");
        if (string.IsNullOrEmpty(models) || string.IsNullOrEmpty(sample)) return;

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
        var cfg = new PluginConfiguration();   // defaults: built-in engine
        EnsurePlugin(cfg);
        using var sp = Services(new Mock<ILibraryManager>(), src, "ffmpeg");
        var gen = sp.GetRequiredService<SubtitleGenerator>();
        Assert.Null(gen.CreateEngine(cfg));
        Assert.Equal(new[] { "en" }, SubtitleGenerator.WantedLanguages(cfg));
        Directory.CreateDirectory(gen.Models.ParakeetDir);
        foreach (var f in Asubz.Plugin.Local.ModelStore.ParakeetFiles)
            File.Copy(Path.Combine(models, f.Name), Path.Combine(gen.Models.ParakeetDir, f.Name), overwrite: true);
        Assert.True(gen.Models.IsReady());

        var reported = new List<double>();
        Assert.True(await gen.ProcessAsync(item, null, new SyncProgress(reported.Add), CancellationToken.None));
        var en = Path.Combine(dir, "Sample Film (2026).en.asubz.srt");
        Assert.Contains("weather", File.ReadAllText(en), StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(dir, "Sample Film (2026).sv.asubz.srt")));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        Assert.Equal(100, reported[^1]);
        Assert.False(await gen.ProcessAsync(item, null, null, CancellationToken.None));
    }

    private sealed class SyncProgress(Action<double> f) : IProgress<double> { public void Report(double v) => f(v); }
}

[Collection("Plugin.Instance")]
public class EngineOutageTests
{
    [Fact]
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
